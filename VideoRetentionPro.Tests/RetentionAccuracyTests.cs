using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using VideoRetentionPro.Infrastructure.Hikvision.Search;
using Xunit;

namespace VideoRetentionPro.Tests;

public class RetentionAccuracyTests
{
    private readonly HikvisionXmlParser _parser = new(NullLogger<HikvisionXmlParser>.Instance);

    private sealed class SimulatedNvrSearchHandler : HttpMessageHandler
    {
        private readonly Func<DateTime, DateTime, DateTime?> _matchResolver;

        public SimulatedNvrSearchHandler(Func<DateTime, DateTime, DateTime?> matchResolver)
        {
            _matchResolver = matchResolver;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            var doc = XDocument.Parse(body);

            var startStr = doc.Descendants().First(e => e.Name.LocalName == "startTime").Value.TrimEnd('Z');
            var endStr = doc.Descendants().First(e => e.Name.LocalName == "endTime").Value.TrimEnd('Z');

            var start = DateTime.SpecifyKind(DateTime.Parse(startStr, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
            var end = DateTime.SpecifyKind(DateTime.Parse(endStr, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

            var match = _matchResolver(start, end);
            string responseXml = match.HasValue
                ? $@"<?xml version=""1.0"" encoding=""UTF-8""?>
                    <CMSearchResult xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                        <responseStatus>true</responseStatus>
                        <responseStatusStrg>OK</responseStatusStrg>
                        <numOfMatches>1</numOfMatches>
                        <matchList>
                            <searchMatchItem>
                                <startTime>{match.Value:yyyy-MM-ddTHH:mm:ss}Z</startTime>
                                <endTime>{match.Value.AddMinutes(5):yyyy-MM-ddTHH:mm:ss}Z</endTime>
                            </searchMatchItem>
                        </matchList>
                    </CMSearchResult>"
                : @"<?xml version=""1.0"" encoding=""UTF-8""?>
                    <CMSearchResult xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                        <responseStatus>true</responseStatus>
                        <responseStatusStrg>NO MATCHES</responseStatusStrg>
                        <numOfMatches>0</numOfMatches>
                        <matchList/>
                    </CMSearchResult>";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseXml, Encoding.UTF8, "application/xml")
            };
        }
    }

    private HikvisionSearchService CreateSearchService()
    {
        var settings = new AppSettings { MaxRetries = 2, MonthsBack = 12 };
        return new HikvisionSearchService(settings, _parser, NullLogger<HikvisionSearchService>.Instance);
    }

    [Fact]
    public async Task WideRangeAndActiveCycle_WhenFirmwareClampsToStartDate_RejectsFake365DaysAndFindsReal62Days()
    {
        // Arrange: DVR V4.21 que tiene grabaciones reales solo desde hace 62 días hasta hoy,
        // pero cuando se consulta un rango de >= 300 días devuelve falsamente startTime == query.start (clamping 365d).
        var searchService = CreateSearchService();
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var realStart = now.AddDays(-62);

        using var client = new HttpClient(new SimulatedNvrSearchHandler((qStart, qEnd) =>
        {
            if ((qEnd - qStart).TotalDays >= 300)
            {
                // Bug real de firmware DVR V4.21: devuelve el borde exacto solicitado
                return qStart.AddSeconds(5);
            }

            if (qEnd < realStart || qStart > now)
                return null;

            return qStart < realStart ? realStart : qStart.AddMinutes(1);
        }))
        {
            BaseAddress = new Uri("http://192.168.1.11/")
        };

        searchService.RegisterDeviceClock(client, now);
        var wideStrategy = new WideRangeSearchStrategy(searchService, NullLogger<WideRangeSearchStrategy>.Instance);

        // Act 1: WideRange debe detectar y rechazar el falso 365d por clamping
        var (wideOk, wideDate) = await wideStrategy.SearchAsync(client, 101, 12, CancellationToken.None);
        wideOk.Should().BeFalse();
        wideDate.Should().BeNull();

        // Act 2: FindActiveCycleStartAsync localiza los 62 días reales con precisión de ~1 día
        var latest = await searchService.FindLatestRecordingAsync(client, 101, CancellationToken.None);
        latest.Should().NotBeNull();

        var (cycleStart, _) = await searchService.FindActiveCycleStartAsync(
            client, 101, latest!.Value, candidateFirstClip: null, maxMonthsBack: 12, minOrphanGapDays: 14, CancellationToken.None);

        cycleStart.Should().NotBeNull();
        var retentionDays = (int)Math.Round((now - cycleStart!.Value).TotalDays);
        retentionDays.Should().BeInRange(61, 63);
    }

    [Fact]
    public async Task FindActiveCycleStartAsync_WhenOrphanLockedClipExists300DaysAgo_SkipsOrphanAndReports70Days()
    {
        // Arrange: 1 clip bloqueado hace 300 días + 230 días de silencio + grabación continua los últimos 70 días.
        var searchService = CreateSearchService();
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var orphanDate = now.AddDays(-300);
        var activeCycleStart = now.AddDays(-70);

        using var client = new HttpClient(new SimulatedNvrSearchHandler((qStart, qEnd) =>
        {
            // ¿El rango incluye el clip huérfano de hace 300 días?
            if (qStart <= orphanDate && qEnd >= orphanDate)
                return orphanDate;

            // ¿El rango se solapa con el ciclo continuo [-70d .. now]?
            if (qEnd >= activeCycleStart && qStart <= now)
                return qStart < activeCycleStart ? activeCycleStart : qStart.AddMinutes(5);

            return null;
        }))
        {
            BaseAddress = new Uri("http://192.168.1.12/")
        };

        searchService.RegisterDeviceClock(client, now);

        // Act
        var (cycleStart, skippedOrphan) = await searchService.FindActiveCycleStartAsync(
            client, 101, latestClip: now, candidateFirstClip: orphanDate, maxMonthsBack: 12, minOrphanGapDays: 14, CancellationToken.None);

        // Assert
        skippedOrphan.Should().BeTrue();
        cycleStart.Should().NotBeNull();
        var measuredDays = (int)Math.Round((now - cycleStart!.Value).TotalDays);
        measuredDays.Should().BeInRange(69, 71);
    }

    [Theory]
    [InlineData(12, 365)]  // 1 año configurado: respeta tope de 1 año si hay video real continuo > 2 años
    [InlineData(24, 420)]  // 2 años configurados: encuentra exactamente los 420 días reales
    [InlineData(36, 900)]  // 3 años configurados: encuentra exactamente los 900 días reales
    public async Task SearchStrategies_StrictlyRespectConfiguredMonthsBackRange_For1_2_And3Years(int configuredMonthsBack, int expectedDaysFound)
    {
        // Arrange: Si la cámara tiene grabaciones reales de 900 días (2.5 años),
        // con MonthsBack=12 (1 año) se acota a ~365d, con MonthsBack=24/36 encuentra el rango correspondiente sin salirse de él.
        var settings = new AppSettings { MaxRetries = 2, MonthsBack = configuredMonthsBack };
        var searchService = new HikvisionSearchService(settings, _parser, NullLogger<HikvisionSearchService>.Instance);
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        int actualDaysOnDisk = configuredMonthsBack == 24 ? 420 : 900;
        var genuineStart = now.AddDays(-actualDaysOnDisk);

        using var client = new HttpClient(new SimulatedNvrSearchHandler((qStart, qEnd) =>
        {
            if (qEnd < genuineStart || qStart > now)
                return null;
            return qStart < genuineStart ? genuineStart : qStart;
        }))
        {
            BaseAddress = new Uri($"http://192.168.1.{configuredMonthsBack}/")
        };

        searchService.RegisterDeviceClock(client, now);
        var wideStrategy = new WideRangeSearchStrategy(searchService, NullLogger<WideRangeSearchStrategy>.Instance);

        // Act
        var (ok, firstClip) = await wideStrategy.SearchAsync(client, 101, configuredMonthsBack, CancellationToken.None);

        // Assert
        ok.Should().BeTrue();
        firstClip.Should().NotBeNull();
        var days = (int)Math.Round((now - firstClip!.Value).TotalDays);
        days.Should().BeInRange(expectedDaysFound - 1, expectedDaysFound + 1);
    }

    [Fact]
    public async Task FindLatestRecordingAsync_WhenCameraStopped35DaysAgo_FindsExactStopDateInsteadOfWindowStart()
    {
        var searchService = CreateSearchService();
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var firstClip = now.AddDays(-120);
        var stoppedAt = now.AddDays(-35);

        using var client = new HttpClient(new SimulatedNvrSearchHandler((qStart, qEnd) =>
        {
            if (qEnd < firstClip || qStart > stoppedAt)
                return null;
            return qStart < firstClip ? firstClip : qStart;
        }))
        {
            BaseAddress = new Uri("http://192.168.1.13/")
        };

        searchService.RegisterDeviceClock(client, now);

        // Act
        var latest = await searchService.FindLatestRecordingAsync(client, 101, CancellationToken.None);

        // Assert: debe encontrar -35d (±2 horas), resultando en ~85 días grabados (no 30)
        latest.Should().NotBeNull();
        Math.Abs((latest!.Value - stoppedAt).TotalHours).Should().BeLessThanOrEqualTo(2.5);
    }

    [Fact]
    public async Task GenerateSmartCheckpoints_AndLowContinuity_CoversBeyond120DaysAndAdjustsEffectiveDays()
    {
        // Arrange: Rango declarado de 300 días; checkpoints deben llegar hasta el día -300 (sin truncar en -120)
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var firstClip = now.AddDays(-300);

        var checkpoints = RecordingIntegrityService.GenerateSmartCheckpoints(firstClip, now, now, isStopped: false);

        checkpoints.Should().NotBeEmpty();
        checkpoints.Min(c => c.start).Date.Should().Be(firstClip.Date);

        // Si solo la mitad de los puntos tienen video (50% < 85%), EffectiveRetentionDays usa RecordedDays
        var searchMock = new Mock<IHikvisionSearchService>();
        searchMock
            .Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(now);

        int idx = 0;
        searchMock
            .Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                idx++;
                bool hasRec = idx % 2 == 0;
                return (hasRec, hasRec ? now : null);
            });

        var integrityService = new RecordingIntegrityService(
            searchMock.Object,
            new AppSettings { AnalysisIntegrityMode = IntegrityAnalysisMode.SmartContinuity },
            NullLogger<RecordingIntegrityService>.Instance);

        var res = await integrityService.EvaluateChannelIntegrityAsync(
            new HttpClient(), 101, firstClip, IntegrityAnalysisMode.SmartContinuity, CancellationToken.None, referenceNow: now);

        res.ContinuityPercentage.Should().BeLessThan(85.0);
        res.EffectiveRetentionDays.Should().Be(res.RecordedDays);
        res.EffectiveRetentionDays.Should().BeLessThan(200);
    }

    [Fact]
    public void XmlParser_MissingResDesc_DeviceTypeNormalization_AndDeviceTime_ShouldParseAccurately()
    {
        // Canal analógico sin nodo <resDesc> debe clasificarse sin señal de video activa (disabled = true)
        string channelsXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <VideoInputChannelList>
                <VideoInputChannel>
                    <id>5</id>
                    <name>ACCESO_PRINCIPAL</name>
                    <resDesc>HD720P30</resDesc>
                </VideoInputChannel>
                <VideoInputChannel>
                    <id>7</id>
                    <name>SALA_EQUIPOS</name>
                    <videoFormat>NTSC</videoFormat>
                </VideoInputChannel>
            </VideoInputChannelList>";

        var disabled = _parser.ParseDisabledVideoChannels(channelsXml);
        disabled[5].Should().BeFalse();
        disabled[7].Should().BeTrue();

        // 2. DVR TurboHD que reporta <deviceType>IPC</deviceType> => debe normalizarse a DVR
        string dvrInfoXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <DeviceInfo>
                <model>DS-7216HUHI-K2</model>
                <serialNumber>SN123</serialNumber>
                <deviceType>IPC</deviceType>
            </DeviceInfo>";

        var info = _parser.ParseDeviceInfo(dvrInfoXml);
        info.DeviceType.Should().Be("DVR");

        // 3. Reloj interno del grabador (/ISAPI/System/time) preserva hora de pared exacta sin desfase UTC-5
        string timeXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <Time>
                <timeMode>manual</timeMode>
                <localTime>2026-12-10T12:55:30-05:00</localTime>
            </Time>";

        var parsedTime = _parser.ParseDeviceTime(timeXml);
        parsedTime.Should().Be(new DateTime(2026, 12, 10, 12, 55, 30, DateTimeKind.Utc));

        // 4. <ResponseStatus> de error en búsqueda devuelve success=false (no 0 grabaciones)
        string errSearchXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <ResponseStatus>
                <statusCode>4</statusCode>
                <statusString>Invalid Operation</statusString>
            </ResponseStatus>";

        var (searchOk, _) = _parser.ParseSearchResponse(errSearchXml);
        searchOk.Should().BeFalse();
    }

    [Fact]
    public async Task RetentionAnalyzer_WhenFallenCameraHasNoVideoTodayButHasClipsOnDisk_DoesNotOmitChannel()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var firstClip = now.AddDays(-81);
        var lastClip = now.AddDays(-1);

        var apiMock = new Mock<IHikvisionApiService>();
        var searchMock = new Mock<IHikvisionSearchService>();
        var settings = new AppSettings
        {
            SkipNoVideo = true,
            AnalysisIntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            MaxConnectionsPerServer = 1
        };

        apiMock.Setup(a => a.CreateAuthenticatedClient(It.IsAny<NvrConfig>())).Returns(new HttpClient());
        apiMock.Setup(a => a.ValidateConnectionAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        apiMock.Setup(a => a.GetDeviceTimeAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>())).ReturnsAsync(now);
        apiMock.Setup(a => a.GetVideoChannelInfoAsync(It.IsAny<HttpClient>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                new Dictionary<int, bool> { [7] = true, [14] = true },
                new Dictionary<int, string> { [7] = "SALA_EQUIPOS" }));
        apiMock.Setup(a => a.GetCamerasAsync(It.IsAny<HttpClient>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<CameraDescriptor>
            {
                new() { ChannelNumber = 7, Name = "SALA_EQUIPOS", CameraType = "Analog", IsOnline = false }
            });
        apiMock.Setup(a => a.FindEarliestRecordingAsync(It.IsAny<HttpClient>(), 701, It.IsAny<CancellationToken>(), It.IsAny<Action<string>>()))
            .ReturnsAsync((firstClip, SearchMethods.ActiveCycleBisection));

        searchMock.Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), 701, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lastClip);
        searchMock.Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), 701, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, lastClip));

        var integrityService = new RecordingIntegrityService(searchMock.Object, settings, NullLogger<RecordingIntegrityService>.Instance);
        var analyzer = new RetentionAnalyzer(settings, apiMock.Object, integrityService, NullLogger<RetentionAnalyzer>.Instance);

        var store = new StoreEntity
        {
            Id = "ST-01",
            Name = "Sucursal Norte",
            Ip = "192.168.10.11",
            Port = 80,
            Username = "admin",
            Password = "Password123!",
            DeviceType = "DVR",
            Enabled = true,
            IsOnline = true
        };

        var (results, _) = await analyzer.AnalyzeStoreWithBufferedOutputAsync(store, 1, 1, CancellationToken.None);

        results.Should().ContainSingle(r => r.Channel == 7);
        var ch7 = results.Single(r => r.Channel == 7);
        ch7.ChannelName.Should().Be("SALA_EQUIPOS");
        ch7.RetentionDays.Should().BeGreaterThanOrEqualTo(80);
        ch7.Status.Should().Be(ChannelStatus.RecordingStopped);
    }

    [Fact]
    public async Task ConsolidatedReportExport_SeparatesDateAndTimeForFirstClipAndLastClip()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(opt =>
            opt.UseInMemoryDatabase(dbName));
        using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        int reportId;
        using (var scope = scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>();
            var store = new StoreEntity { Id = "ST-01", Name = "Sucursal Central", Ip = "192.168.1.11", Port = 80, Username = "admin", Password = "p" };
            var report = new ConsolidatedReportEntity
            {
                Name = "Reporte Diciembre",
                PeriodStart = new DateTime(2026, 12, 1),
                PeriodEnd = new DateTime(2026, 12, 10),
                CreatedAt = DateTime.UtcNow,
                TotalStores = 1,
                TotalChannels = 1,
                AvgRetentionDays = 75
            };
            var run = new AnalysisRunEntity
            {
                Store = store,
                StoreId = store.Id,
                StartTime = new DateTime(2026, 12, 10, 15, 30, 0, DateTimeKind.Utc),
                ValidationStatus = "APROBADA",
                ConsolidatedReport = report
            };
            run.ChannelResults.Add(new ChannelResultEntity
            {
                ChannelNumber = 1,
                ChannelName = "EXTERIOR",
                FirstClipDate = new DateTime(2026, 9, 26, 8, 14, 29, DateTimeKind.Utc),
                LastClipDate = new DateTime(2026, 12, 10, 15, 22, 45, DateTimeKind.Utc),
                RetentionDays = 75,
                RecordedDays = 75,
                ContinuityPercentage = 100,
                Status = "OK",
                MethodUsed = SearchMethods.RangeSearchWide,
                IsApproved = true
            });
            ctx.Stores.Add(store);
            ctx.ConsolidatedReports.Add(report);
            ctx.AnalysisRuns.Add(run);
            await ctx.SaveChangesAsync();
            reportId = report.Id;
        }

        var reportService = new VideoRetentionPro.Application.Reports.ConsolidatedReportService(
            scopeFactory,
            NullLogger<VideoRetentionPro.Application.Reports.ConsolidatedReportService>.Instance);

        var tempExcel = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_export_{Guid.NewGuid():N}.xlsx");
        try
        {
            await reportService.ExportToExcelAsync(reportId, tempExcel);

            using var wb = new ClosedXML.Excel.XLWorkbook(tempExcel);
            var ws = wb.Worksheet("Detalle por Canal");

            ws.Cell(1, 5).GetString().Should().Be("Fecha Primer Clip");
            ws.Cell(1, 6).GetString().Should().Be("Hora Primer Clip");
            ws.Cell(1, 7).GetString().Should().Be("Fecha Último Clip");
            ws.Cell(1, 8).GetString().Should().Be("Hora Último Clip");

            ws.Cell(2, 5).GetString().Should().Be("26/09/2026");
            ws.Cell(2, 6).GetString().Should().Be("08:14:29");
            ws.Cell(2, 7).GetString().Should().Be("10/12/2026");
            ws.Cell(2, 8).GetString().Should().Be("15:22:45");
        }
        finally
        {
            if (System.IO.File.Exists(tempExcel))
                System.IO.File.Delete(tempExcel);
        }
    }

    [Fact]
    public void DvrCompatibility_EmptyUserSlots_ClonedUserTemplate_Ver10LogSearch_AndSmartFormats_WorkCorrectly()
    {
        // 1. ParseUsers ignora ranuras vacías (<userName></userName>) típicas de DVRs de 16/32 slots
        string dvrUsersXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <UserList xmlns=""http://www.hikvision.com/ver10/XMLSchema"">
                <User><id>1</id><userName>admin</userName><userLevel>Administrator</userLevel></User>
                <User><id>2</id><userName></userName><userLevel>Viewer</userLevel></User>
                <User><id>3</id><userName>   </userName><userLevel>Operator</userLevel></User>
            </UserList>";

        var users = _parser.ParseUsers(dvrUsersXml);
        users.Should().ContainSingle(u => u.UserName == "admin");

        // 2. BuildClonedUserFromTemplateXml conserva estructura nativa ver10 del DVR y aplica userLevel en minúsculas
        string slotTemplate = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <User version=""1.0"" xmlns=""http://www.hikvision.com/ver10/XMLSchema"">
                <id>2</id>
                <userName></userName>
                <priority>medium</priority>
                <bondIpAddressList><bondIpAddress><id>1</id><ipAddress>0.0.0.0</ipAddress></bondIpAddress></bondIpAddressList>
                <userLevel>Viewer</userLevel>
            </User>";

        var createReq = new VideoRetentionPro.Domain.DTOs.CreateNvrUserRequest
        {
            UserName = "operador_monitoreo",
            Password = "Password123!",
            UserLevel = "Operator"
        };

        var clonedXml = _parser.BuildClonedUserFromTemplateXml(slotTemplate, createReq, 2, adminPassword: null, lowercaseUserLevel: true);
        clonedXml.Should().NotBeNull();
        clonedXml.Should().Contain("http://www.hikvision.com/ver10/XMLSchema");
        clonedXml.Should().Contain("<userName>operador_monitoreo</userName>");
        clonedXml.Should().Contain("<userLevel>operator</userLevel>");
        clonedXml.Should().Contain("<bondIpAddressList>");

        // BuildLogSearchXml soporta namespace ver10 para firmwares heredados V3.3/V3.4
        var logXml = _parser.BuildLogSearchXml(
            new DateTime(2026, 12, 11, 8, 0, 0),
            new DateTime(2026, 12, 11, 9, 0, 0),
            "Operation",
            xmlNamespace: "http://www.hikvision.com/ver10/XMLSchema");
        logXml.Should().Contain("http://www.hikvision.com/ver10/XMLSchema");

        // 4. ParseSmartDiskDetails soporta <powerOnDays> y <rawValue> compuesto "40120 (0x9cb8)"
        string smartDaysXml = @"<SMARTTestStatus><diskModel>WD40PURZ</diskModel><diskSerial>WD-WCC7K123</diskSerial><powerOnDays>1500</powerOnDays></SMARTTestStatus>";
        var (hoursFromDays, serial1, model1) = _parser.ParseSmartDiskDetails(smartDaysXml);
        hoursFromDays.Should().Be(36000);
        serial1.Should().Be("WD-WCC7K123");
        model1.Should().Be("WD40PURZ");

        string smartCompoundRawXml = @"<smartInfo><smartAttribute><attributeID>09</attributeID><attributeName>Power_On_Hours</attributeName><rawValue>40120 (0x9cb8)</rawValue></smartAttribute></smartInfo>";
        var (hoursCompound, _, _) = _parser.ParseSmartDiskDetails(smartCompoundRawXml);
        hoursCompound.Should().Be(40120);
    }

    [Fact]
    public async Task HealthService_AlertsPreventiveWear_WhenDiskExceeds4YearsPowerOnHours()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(opt =>
            opt.UseInMemoryDatabase(dbName));
        using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        using (var scope = scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>();
            ctx.Stores.Add(new StoreEntity { Id = "S1", Name = "Sucursal Sur", Ip = "192.168.1.1", Port = 80, Username = "admin", Password = "p" });
            ctx.DiskInventory.Add(new DiskInventoryEntity
            {
                Id = "D1",
                StoreId = "S1",
                SlotId = "1",
                Status = "ok",
                PowerOnHours = 38000, // > 35040h (4 años)
                IsCurrentlyDetected = true,
                IsRetired = false,
                LastSeen = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        var healthService = new VideoRetentionPro.Application.Inventory.HealthService(scopeFactory);
        var alerts = await healthService.GetAlertsAsync();

        alerts.Should().ContainSingle(a => a.Category == "Disco" && a.Severity == "Media" && a.Detail.Contains("Desgaste preventivo"));
    }

    [Fact]
    public async Task NvrUserManagement_CountsOfflineStoresAsFailedInSync_WritesBulkCsv_AndDetectsWorkerHeartbeat()
    {
        var services = new ServiceCollection();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(opt =>
            opt.UseInMemoryDatabase(dbName));
        using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        using (var scope = scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>();
            ctx.Stores.Add(new StoreEntity { Id = "ONLINE-1", Name = "Tienda Online", Ip = "192.168.10.11", Port = 80, Username = "admin", Password = "p", Enabled = true });
            ctx.Stores.Add(new StoreEntity { Id = "OFFLINE-2", Name = "Tienda Caida", Ip = "192.168.10.99", Port = 80, Username = "admin", Password = "p", Enabled = true });
            ctx.NvrUserSessions.Add(new NvrUserSessionHistoryEntity
            {
                Id = Guid.NewGuid().ToString(),
                StoreId = "ONLINE-1",
                UserName = "admin",
                RemoteIp = "192.168.1.50",
                LoginTime = DateTime.UtcNow.AddMinutes(-10),
                LastHeartbeatAt = DateTime.UtcNow.AddMinutes(-1),
                IsActive = true,
                CaptureSource = "ServerWorker24/7"
            });
            await ctx.SaveChangesAsync();
        }

        var apiMock = new Mock<IHikvisionApiService>();
        apiMock.Setup(a => a.CreateAuthenticatedClient(It.Is<NvrConfig>(c => c.Ip == "192.168.10.11")))
            .Returns(new HttpClient { BaseAddress = new Uri("http://192.168.10.11/") });
        apiMock.Setup(a => a.CreateAuthenticatedClient(It.Is<NvrConfig>(c => c.Ip == "192.168.10.99")))
            .Returns(new HttpClient { BaseAddress = new Uri("http://192.168.10.99/") });

        apiMock.Setup(a => a.GetUsersAsync(It.Is<HttpClient>(c => c.BaseAddress!.Host == "192.168.10.11"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrUser> { new() { Id = "1", UserName = "admin", UserLevel = "Administrator" } });
        apiMock.Setup(a => a.GetUsersAsync(It.Is<HttpClient>(c => c.BaseAddress!.Host == "192.168.10.99"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NvrUser>());

        var mgmtService = new VideoRetentionPro.Application.Security.NvrUserManagementService(
            scopeFactory,
            apiMock.Object,
            NullLogger<VideoRetentionPro.Application.Security.NvrUserManagementService>.Instance);

        var syncRes = await mgmtService.SyncAndAuditAllStoresAsync();
        syncRes.SucceededCount.Should().Be(1);
        syncRes.FailedCount.Should().Be(1);
        mgmtService.LastBulkReportFilePath.Should().NotBeNullOrWhiteSpace();
        System.IO.File.Exists(mgmtService.LastBulkReportFilePath!).Should().BeTrue();

        var (workerActive, workerLabel, _) = await mgmtService.GetForensicWorkerStatusAsync();
        workerActive.Should().BeTrue();
        workerLabel.Should().Contain("Activo");
    }

    [Fact]
    public void NetworkMonitorBackgroundService_AppliesAdaptiveBackoffToOfflineStores_AndResetsOnImmediateTrigger()
    {
        var storeServiceMock = new Mock<IStoreService>();
        var apiMock = new Mock<IHikvisionApiService>();
        var settings = new AppSettings();
        var nvrStatus = new VideoRetentionPro.Application.NvrStatus.NvrStatusService(
            apiMock.Object, storeServiceMock.Object, settings, NullLogger<VideoRetentionPro.Application.NvrStatus.NvrStatusService>.Instance);
        var monitor = new VideoRetentionPro.Application.NvrStatus.NetworkMonitorBackgroundService(
            storeServiceMock.Object, nvrStatus, settings, NullLogger<VideoRetentionPro.Application.NvrStatus.NetworkMonitorBackgroundService>.Instance);

        var stores = new List<StoreEntity>
        {
            new() { Id = "S-OK", Name = "Online" },
            new() { Id = "S-DOWN", Name = "Offline" }
        };

        var t0 = new DateTime(2026, 12, 11, 18, 0, 0, DateTimeKind.Utc);

        // 1er fallo: aún se permite reintentar en el siguiente ciclo inmediato
        monitor.RecordCheckOutcome("S-DOWN", isOnline: false, t0);
        monitor.SelectStoresDueForCheck(stores, t0.AddSeconds(30)).Should().HaveCount(2);

        // 2do fallo consecutivo: entra en enfriamiento de 2 minutos
        monitor.RecordCheckOutcome("S-DOWN", isOnline: false, t0.AddSeconds(30));
        monitor.SelectStoresDueForCheck(stores, t0.AddSeconds(60)).Select(s => s.Id).Should().BeEquivalentTo(new[] { "S-OK" });
        monitor.SelectStoresDueForCheck(stores, t0.AddMinutes(3)).Should().HaveCount(2);

        // TriggerImmediateCheck limpia el backoff al instante
        monitor.RecordCheckOutcome("S-DOWN", isOnline: false, t0.AddMinutes(3));
        monitor.TriggerImmediateCheck();
        monitor.SelectStoresDueForCheck(stores, t0.AddMinutes(3).AddSeconds(5)).Should().HaveCount(2);
    }

    [Fact]
    public void ResolveUserForensicTrace_RecoversCreationFromCfgParaSecurityAndLocal_AndNeverUsesRoutineLoginsAsCreationDate()
    {
        var priorAuditUtc = new DateTime(2026, 11, 9, 13, 49, 0, DateTimeKind.Utc);
        var realCreationLocal = new DateTime(2026, 11, 12, 16, 20, 0, DateTimeKind.Local);
        var laterLoginLocal = new DateTime(2026, 12, 10, 9, 15, 0, DateTimeKind.Local);
        var detectedUtc = new DateTime(2026, 12, 14, 13, 38, 52, DateTimeKind.Utc);

        var logsWithCfg = new List<VideoRetentionPro.Domain.DTOs.SecurityLogEventDto>
        {
            new()
            {
                MajorType = "Operation",
                MinorType = "remoteLogin",
                Timestamp = laterLoginLocal,
                UserName = "operador_temporal",
                RemoteIp = "192.168.1.30",
                Details = "Inicio de Sesión Remoto"
            },
            new()
            {
                MajorType = "Operation",
                MinorType = "remoteCfgPara",
                Timestamp = realCreationLocal,
                UserName = "admin",
                RemoteIp = "192.168.1.20",
                Details = "Creación/Modificación de Cuentas de Usuario (security)"
            }
        };

        var trace = VideoRetentionPro.Application.Security.NvrUserManagementService.ResolveUserForensicTrace(
            logsWithCfg,
            liveSessions: null,
            userName: "operador_temporal",
            nvrUserId: 2,
            minAllowedCreationUtc: priorAuditUtc,
            maxAllowedCreationUtc: detectedUtc);

        trace.CreatedAtUtc.Should().Be(realCreationLocal.ToUniversalTime());
        trace.CreatedByUser.Should().Be("admin");
        trace.SourceIp.Should().Be("192.168.1.20");

        var logsOnlyLogins = new List<VideoRetentionPro.Domain.DTOs.SecurityLogEventDto>
        {
            new()
            {
                MajorType = "Operation",
                MinorType = "remoteLogin",
                Timestamp = laterLoginLocal,
                UserName = "operador_monitoreo",
                RemoteIp = "192.168.1.40",
                Details = "Inicio de Sesión Remoto"
            }
        };
        var liveSessions = new List<NvrSession>
        {
            new() { UserName = "operador_monitoreo", IpAddress = "192.168.1.40", LoginTime = DateTime.Now }
        };

        var loginOnlyTrace = VideoRetentionPro.Application.Security.NvrUserManagementService.ResolveUserForensicTrace(
            logsOnlyLogins,
            liveSessions,
            userName: "operador_monitoreo",
            nvrUserId: 3);

        loginOnlyTrace.CreatedAtUtc.Should().BeNull();
        loginOnlyTrace.CreatedByUser.Should().BeNull();
        loginOnlyTrace.SourceIp.Should().Be("192.168.1.40");

        var adminTrace = VideoRetentionPro.Application.Security.NvrUserManagementService.ResolveUserForensicTrace(
            logsWithCfg,
            liveSessions,
            userName: "admin",
            nvrUserId: 1);

        adminTrace.CreatedAtUtc.Should().BeNull();
    }

    [Fact]
    public void NvrUserAccountItemViewModel_NeverDisguisesAuditDetectionDateAsCreationDate()
    {
        var auditTimeUtc = new DateTime(2026, 12, 14, 13, 38, 52, DateTimeKind.Utc);

        var unknownCreationEntity = new NvrUserAccountEntity
        {
            StoreId = "ST-01",
            NvrUserId = 2,
            UserName = "operador_temporal",
            UserLevel = "Viewer",
            FirstDetectedAt = auditTimeUtc,
            LastSeenAt = auditTimeUtc,
            CreatedAtOnDevice = null
        };

        var vmUnknown = new VideoRetentionPro.Presentation.ViewModels.NvrUserAccountItemViewModel(unknownCreationEntity);
        vmUnknown.FormattedDate.Should().Be("Sin log en NVR");
        vmUnknown.FormattedDetectedDate.Should().Be(auditTimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));

        var factoryAdminEntity = new NvrUserAccountEntity
        {
            StoreId = "ST-01",
            NvrUserId = 1,
            UserName = "admin",
            UserLevel = "Administrator",
            FirstDetectedAt = auditTimeUtc,
            LastSeenAt = auditTimeUtc,
            CreatedAtOnDevice = null
        };

        var vmAdmin = new VideoRetentionPro.Presentation.ViewModels.NvrUserAccountItemViewModel(factoryAdminEntity);
        vmAdmin.FormattedDate.Should().Be("Cuenta de fábrica");
    }

    [Fact]
    public void HikvisionXmlParser_SupportsLegacyStdCgiMetaDomainAndChannelSuffixedLogDescriptors()
    {
        // 1. BuildLogSearchXml respeta log.std-cgi.com/Operation/remoteCfgPara en DVRs V3.3.2
        var stdXml = _parser.BuildLogSearchXml(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc),
            "log.std-cgi.com/Operation/remoteCfgPara");
        stdXml.Should().Contain("<metaId>log.std-cgi.com/Operation/remoteCfgPara</metaId>");

        // 2. ParseSecurityLogs ignora sufijos numéricos de canal (/1) en metaId heredados y limpia IP 0.0.0.0
        var v332Response = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
            <CMSearchResult xmlns=""urn:psialliance-org"">
                <responseStatus>true</responseStatus>
                <responseStatusStrg>OK</responseStatusStrg>
                <numOfMatches>1</numOfMatches>
                <matchList>
                    <searchMatchItem>
                        <logDescriptor>
                            <metaId>log.com/Operation/localCfgPara/1</metaId>
                            <StartDateTime>2026-11-11T10:25:30Z</StartDateTime>
                            <localId>A0</localId>
                            <paraType>security</paraType>
                            <userName>admin</userName>
                            <ipAddress>0.0.0.0</ipAddress>
                        </logDescriptor>
                    </searchMatchItem>
                </matchList>
            </CMSearchResult>";

        var logs = _parser.ParseSecurityLogs(v332Response);
        logs.Should().ContainSingle();
        logs[0].MajorType.Should().Be("Operation");
        logs[0].MinorType.Should().Be("localCfgPara");
        logs[0].RemoteIp.Should().BeEmpty();
        logs[0].Details.Should().Contain("Cuentas de Usuario");
    }

    [Fact]
    public void DatabaseConfiguration_ResolvesProvidersAndNormalizesSqlitePaths()
    {
        var defaultConfig = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var (defProvider, defConn) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings(defaultConfig);
        defProvider.Should().Be(VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlite);
        defConn.Should().Contain("hikvision-audit.db");

        var sqliteRelConfig = Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder(),
            new Dictionary<string, string?>
            {
                ["Database:Provider"] = "Sqlite",
                ["ConnectionStrings:DefaultConnection"] = "Data Source=data/custom.db"
            })
            .Build();
        var (relProvider, relConn) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings(sqliteRelConfig);
        relProvider.Should().Be(VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlite);
        var sqliteBuilder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(relConn);
        System.IO.Path.IsPathRooted(sqliteBuilder.DataSource).Should().BeTrue();
        sqliteBuilder.DataSource.Should().EndWith(System.IO.Path.Combine("data", "custom.db"));

        var sqlServerInferredConfig = Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder(),
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=SampleDb;Trusted_Connection=True;"
            })
            .Build();
        var (sqlProvider, _) = VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ResolveSettings(sqlServerInferredConfig);
        sqlProvider.Should().Be(VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlServer);
    }

    [Fact]
    public async Task Sqlite_InitializeAndDemoSeeder_CreatesWalSchemaAndTriggersPreventiveHealthAlert()
    {
        var tempDbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hikaudit_test_{Guid.NewGuid():N}.db");
        var connStr = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = tempDbPath }.ConnectionString;

        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(opt =>
                VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ConfigureDbContext(
                    opt,
                    VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlite,
                    connStr));

            using var provider = services.BuildServiceProvider();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

            using (var scope = scopeFactory.CreateScope())
            {
                var ctx = scope.ServiceProvider.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>();
                await VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.InitializeDatabaseAsync(
                    ctx,
                    VideoRetentionPro.Infrastructure.Persistence.DatabaseConfiguration.ProviderSqlite);

                await VideoRetentionPro.Infrastructure.Persistence.DemoDataSeeder.SeedAsync(ctx);
                await VideoRetentionPro.Infrastructure.Persistence.DemoDataSeeder.SeedAsync(ctx);

                (await ctx.Stores.CountAsync()).Should().Be(6);
                (await ctx.NvrDevices.CountAsync()).Should().Be(6);
                (await ctx.DiskInventory.CountAsync()).Should().Be(6);
                (await ctx.ConsolidatedReports.CountAsync()).Should().Be(1);
                (await ctx.SecurityAlerts.CountAsync()).Should().Be(2);
            }

            var healthService = new VideoRetentionPro.Application.Inventory.HealthService(scopeFactory);
            var alerts = await healthService.GetAlertsAsync();
            alerts.Should().Contain(a => a.Category == "Disco" && a.Detail.Contains("Desgaste preventivo"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var path in new[] { tempDbPath, tempDbPath + "-wal", tempDbPath + "-shm" })
            {
                if (System.IO.File.Exists(path))
                {
                    System.IO.File.Delete(path);
                }
            }
        }
    }

    [Fact]
    public void ParseSearchResponse_PreservesExactNvrWallClock_WithoutLocalTimezoneShiftAcrossMidnight()
    {
        const string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <CMSearchResult xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <responseStatus>true</responseStatus>
                <responseStatusStrg>OK</responseStatusStrg>
                <numOfMatches>1</numOfMatches>
                <matchList>
                    <searchMatchItem>
                        <startTime>2026-05-10T02:15:30Z</startTime>
                        <endTime>2026-05-10T02:20:00Z</endTime>
                    </searchMatchItem>
                </matchList>
            </CMSearchResult>";

        var (ok, parsed) = _parser.ParseSearchResponse(xml);

        ok.Should().BeTrue();
        parsed.Should().Be(new DateTime(2026, 5, 10, 2, 15, 30, DateTimeKind.Utc));
    }

    [Fact]
    public void HikvisionApiService_CachedClient_SurvivesExternalDisposeAndRemainsUsable()
    {
        var appSettings = new AppSettings { MaxRetries = 1, TimeoutSeconds = 5 };
        var searchMock = new Mock<IHikvisionSearchService>();
        using var apiService = new VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService(
            appSettings,
            null!,
            _parser,
            Array.Empty<ISearchStrategy>(),
            searchMock.Object,
            NullLogger<VideoRetentionPro.Infrastructure.Hikvision.Client.HikvisionApiService>.Instance);

        var config = new NvrConfig { Ip = "192.168.10.99", Port = 80, Username = "admin", Password = "Password123!", Protocol = "http" };

        HttpClient firstRef;
        using (var scopedClient = apiService.CreateAuthenticatedClient(config))
        {
            firstRef = scopedClient;
        }

        var secondRef = apiService.CreateAuthenticatedClient(config);
        secondRef.Should().BeSameAs(firstRef);
        Action accessHeaders = () => _ = secondRef.DefaultRequestHeaders.Accept.Count;
        accessHeaders.Should().NotThrow();
    }

    [Fact]
    public async Task EventAggregator_ConcurrentSubscribeUnsubscribePublish_IsThreadSafeAndIsolatesSubscriberFaults()
    {
        var aggregator = new VideoRetentionPro.Application.Common.EventAggregator();
        int delivered = 0;

        aggregator.Subscribe<int>(_ => throw new InvalidOperationException("Simulated faulty subscriber"));
        aggregator.Subscribe<int>(_ => Interlocked.Increment(ref delivered));

        var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
        {
            for (int j = 0; j < 100; j++)
            {
                Action<int> temp = _ => { };
                aggregator.Subscribe(temp);
                aggregator.Publish(j);
                aggregator.Unsubscribe(temp);
            }
        }));

        await Task.WhenAll(tasks);
        delivered.Should().Be(1200);
    }

    [Fact]
    public async Task AnalysisReviewService_ZeroContinuityAndZeroRetention_DoesNotInflateTo100Percent()
    {
        var services = new ServiceCollection();
        var dbName = "ZeroContinuityTest_" + Guid.NewGuid();
        services.AddDbContext<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>(opt =>
            opt.UseInMemoryDatabase(dbName));

        using var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        using (var scope = scopeFactory.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<VideoRetentionPro.Infrastructure.Persistence.RetentionContext>();
            ctx.Stores.Add(new StoreEntity
            {
                Id = "ST-ZERO",
                Name = "Tienda Caída",
                Ip = "192.168.10.50",
                Port = 80,
                Username = "admin",
                Password = "Password123!"
            });
            await ctx.SaveChangesAsync();
        }

        var reviewService = new VideoRetentionPro.Application.Reports.AnalysisReviewService(
            scopeFactory,
            new AppSettings(),
            NullLogger<VideoRetentionPro.Application.Reports.AnalysisReviewService>.Instance);

        await reviewService.SaveAnalysisAsync(new List<ChannelResult>
        {
            new() { StoreId = "ST-ZERO", Channel = 1, Status = "ERROR", RetentionDays = 0, ContinuityPercentage = 0.0 },
            new() { StoreId = "ST-ZERO", Channel = 2, Status = "NO_RECORDINGS", RetentionDays = 0, ContinuityPercentage = 0.0 }
        });

        var pending = await reviewService.GetPendingReviewAsync();
        pending.Should().ContainSingle(p => p.StoreId == "ST-ZERO");
        pending[0].AvgRetentionDays.Should().Be(0.0);
        pending[0].AvgContinuityPercentage.Should().Be(0.0);
    }
}
