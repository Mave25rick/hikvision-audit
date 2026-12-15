using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;

namespace VideoRetentionPro.Infrastructure.Persistence;

/// <summary>
/// Pobla una base de datos aislada con un escenario sintético realista para pruebas y demostración
/// sin requerir acceso a grabadores físicos.
/// </summary>
public static class DemoDataSeeder
{
    /// <summary>
    /// Inserta tiendas, dispositivos NVR/DVR, cámaras, discos S.M.A.R.T., análisis aprobados y eventos de cuentas NVR
    /// si la base de datos aún no contiene registros.
    /// </summary>
    public static async Task SeedAsync(RetentionContext context, CancellationToken ct = default)
    {
        if (await context.Stores.AnyAsync(ct))
            return;

        var now = DateTime.UtcNow;

        var northGroup = new StoreGroupEntity
        {
            Name = "Zona Norte",
            Description = "Sucursales regionales del corredor norte",
            CreatedAt = now.AddDays(-60)
        };
        var southGroup = new StoreGroupEntity
        {
            Name = "Zona Sur",
            Description = "Sedes logísticas y almacenes sur",
            CreatedAt = now.AddDays(-60)
        };
        context.StoreGroups.AddRange(northGroup, southGroup);
        await context.SaveChangesAsync(ct);

        var stores = new List<StoreEntity>
        {
            new() { Id = "ST-001", Name = "Sucursal Norte", GroupId = northGroup.Id, DeviceType = "NVR", Ip = "192.168.10.11", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = true, LastOnlineCheck = now, ActiveSessionCount = 2 },
            new() { Id = "ST-002", Name = "Sucursal Centro", GroupId = northGroup.Id, DeviceType = "NVR", Ip = "192.168.10.12", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = true, LastOnlineCheck = now, ActiveSessionCount = 1 },
            new() { Id = "ST-003", Name = "Almacén Este", GroupId = southGroup.Id, DeviceType = "DVR", Ip = "192.168.10.13", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = true, LastOnlineCheck = now, ActiveSessionCount = 1 },
            new() { Id = "ST-004", Name = "Sede Sur", GroupId = southGroup.Id, DeviceType = "NVR", Ip = "192.168.10.14", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = true, LastOnlineCheck = now, ActiveSessionCount = 1 },
            new() { Id = "ST-005", Name = "Planta Logística", GroupId = southGroup.Id, DeviceType = "DVR", Ip = "192.168.10.15", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = true, LastOnlineCheck = now, ActiveSessionCount = 1 },
            new() { Id = "ST-006", Name = "Oficina Oeste", GroupId = northGroup.Id, DeviceType = "DVR", Ip = "192.168.10.16", Port = 80, Username = "admin", Password = "DemoPassword1!", Protocol = "http", Enabled = true, IsOnline = false, LastOnlineCheck = now.AddMinutes(-2), ActiveSessionCount = 0 }
        };
        context.Stores.AddRange(stores);

        var devices = new List<NvrDeviceEntity>
        {
            new() { StoreId = "ST-001", Model = "DS-7716NXI-K4/16P", FirmwareVersion = "V4.84.025", SerialNumber = "DEMO-NVR-001", MacAddress = "02:00:00:10:00:01", DeviceName = "NVR-NORTE-01", DeviceType = "NVR", HardwareVersion = "B-R-K4-00", FirstSeen = now.AddDays(-45), LastSeen = now, IsCurrentlyDetected = true },
            new() { StoreId = "ST-002", Model = "DS-7616NI-K2", FirmwareVersion = "V4.76.005", SerialNumber = "DEMO-NVR-002", MacAddress = "02:00:00:10:00:02", DeviceName = "NVR-CENTRO-01", DeviceType = "NVR", HardwareVersion = "B-R-K2-00", FirstSeen = now.AddDays(-45), LastSeen = now, IsCurrentlyDetected = true },
            new() { StoreId = "ST-003", Model = "DS-7216HUHI-K2", FirmwareVersion = "V4.21.000", SerialNumber = "DEMO-NVR-003", MacAddress = "02:00:00:10:00:03", DeviceName = "DVR-ESTE-01", DeviceType = "DVR", HardwareVersion = "0x0", FirstSeen = now.AddDays(-45), LastSeen = now, IsCurrentlyDetected = true },
            new() { StoreId = "ST-004", Model = "DS-7716NXI-K4", FirmwareVersion = "V4.84.025", SerialNumber = "DEMO-NVR-004", MacAddress = "02:00:00:10:00:04", DeviceName = "NVR-SUR-01", DeviceType = "NVR", HardwareVersion = "B-R-K4-00", FirstSeen = now.AddDays(-45), LastSeen = now, IsCurrentlyDetected = true },
            new() { StoreId = "ST-005", Model = "DS-7316HQHI-K4", FirmwareVersion = "V3.5.50", SerialNumber = "DEMO-NVR-005", MacAddress = "02:00:00:10:00:05", DeviceName = "DVR-PLANTA-01", DeviceType = "DVR", HardwareVersion = "0x0", FirstSeen = now.AddDays(-45), LastSeen = now, IsCurrentlyDetected = true },
            new() { StoreId = "ST-006", Model = "DS-7216HUHI-F2/N", FirmwareVersion = "V3.4.80", SerialNumber = "DEMO-NVR-006", MacAddress = "02:00:00:10:00:06", DeviceName = "DVR-OESTE-01", DeviceType = "DVR", HardwareVersion = "0x0", FirstSeen = now.AddDays(-45), LastSeen = now.AddHours(-6), IsCurrentlyDetected = false }
        };
        context.NvrDevices.AddRange(devices);

        var cameras = new List<CameraInventoryEntity>
        {
            new() { StoreId = "ST-001", ChannelNumber = 1, ChannelName = "Acceso Principal", CameraType = "IP", Model = "DS-2CD2143G2-I", SerialNumber = "DEMO-CAM-101", IpAddress = "192.168.254.2", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-001", ChannelNumber = 2, ChannelName = "Caja / Atención", CameraType = "IP", Model = "DS-2CD1343G0-I", SerialNumber = "DEMO-CAM-102", IpAddress = "192.168.254.3", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-001", ChannelNumber = 3, ChannelName = "Pasillo Bóveda", CameraType = "IP", Model = "DS-2CD2143G2-I", SerialNumber = "DEMO-CAM-103", IpAddress = "192.168.254.4", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-001", ChannelNumber = 4, ChannelName = "Exterior Estacionamiento", CameraType = "IP", Model = "DS-2CD1043G0-I", SerialNumber = "DEMO-CAM-104", IpAddress = "192.168.254.5", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-002", ChannelNumber = 1, ChannelName = "Recepción", CameraType = "IP", Model = "DS-2CD2143G2-I", SerialNumber = "DEMO-CAM-201", IpAddress = "192.168.254.10", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-002", ChannelNumber = 2, ChannelName = "Patio Carga", CameraType = "IP", Model = "DS-2CD1043G0-I", SerialNumber = "DEMO-CAM-202", IpAddress = "192.168.254.11", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-003", ChannelNumber = 1, ChannelName = "Portón Despacho", CameraType = "Analog", Model = "TurboHD", SerialNumber = "", IpAddress = "", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-003", ChannelNumber = 2, ChannelName = "Acceso Almacén", CameraType = "Analog", Model = "TurboHD", SerialNumber = "", IpAddress = "", IsOnline = false, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-003", ChannelNumber = 3, ChannelName = "Estantería Norte", CameraType = "Analog", Model = "TurboHD", SerialNumber = "", IpAddress = "", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-004", ChannelNumber = 1, ChannelName = "Entrada Vehicular", CameraType = "IP", Model = "DS-2CD2043G2-I", SerialNumber = "DEMO-CAM-401", IpAddress = "192.168.254.21", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-004", ChannelNumber = 2, ChannelName = "Muelle 01", CameraType = "IP", Model = "DS-2CD2043G2-I", SerialNumber = "DEMO-CAM-402", IpAddress = "192.168.254.22", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-005", ChannelNumber = 1, ChannelName = "Línea Empaque", CameraType = "Analog", Model = "TurboHD", SerialNumber = "", IpAddress = "", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-005", ChannelNumber = 2, ChannelName = "Sala Servidores", CameraType = "Analog", Model = "TurboHD", SerialNumber = "", IpAddress = "", IsOnline = true, FirstSeen = now.AddDays(-45), LastSeen = now }
        };
        context.CameraInventory.AddRange(cameras);

        var disks = new List<DiskInventoryEntity>
        {
            new() { StoreId = "ST-001", SlotId = "1", Name = "hdd1", Model = "WD40PURZ-85TTDY0", SerialNumber = "DEMO-HDD-001", HddType = "SATA", Status = "ok", CapacityMb = 3815447, PowerOnHours = 12450, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-001", SlotId = "2", Name = "hdd2", Model = "WD40PURZ-85TTDY0", SerialNumber = "DEMO-HDD-002", HddType = "SATA", Status = "ok", CapacityMb = 3815447, PowerOnHours = 12448, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-002", SlotId = "1", Name = "hdd1", Model = "ST6000VX001-2BD186", SerialNumber = "DEMO-HDD-003", HddType = "SATA", Status = "ok", CapacityMb = 5723166, PowerOnHours = 21300, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-003", SlotId = "1", Name = "hdd1", Model = "WD40EJRX-89AKWY0", SerialNumber = "DEMO-HDD-004", HddType = "SATA", Status = "ok", CapacityMb = 3815447, PowerOnHours = 38420, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-004", SlotId = "1", Name = "hdd1", Model = "ST8000VX004-2M1101", SerialNumber = "DEMO-HDD-005", HddType = "SATA", Status = "ok", CapacityMb = 7630885, PowerOnHours = 9180, FirstSeen = now.AddDays(-45), LastSeen = now },
            new() { StoreId = "ST-005", SlotId = "1", Name = "hdd1", Model = "WD40PURZ-85TTDY0", SerialNumber = "DEMO-HDD-006", HddType = "SATA", Status = "abnormal", CapacityMb = 3815447, PowerOnHours = 31120, FirstSeen = now.AddDays(-45), LastSeen = now }
        };
        context.DiskInventory.AddRange(disks);

        var consolidated = new ConsolidatedReportEntity
        {
            Name = "Consolidado Mensual - Auditoría General",
            PeriodStart = now.Date.AddDays(-7),
            PeriodEnd = now.Date,
            CreatedAt = now.AddHours(-2),
            CreatedBy = "Audit Console",
            Notes = "Control mensual de retención reglamentaria y continuidad.",
            TotalStores = 3,
            TotalChannels = 9,
            AvgRetentionDays = 65.4
        };
        context.ConsolidatedReports.Add(consolidated);
        await context.SaveChangesAsync(ct);

        var runNorth = new AnalysisRunEntity
        {
            StoreId = "ST-001",
            StartTime = now.AddHours(-5),
            EndTime = now.AddHours(-4).AddMinutes(-52),
            Status = "Completed",
            ValidationStatus = "APROBADA",
            AnalysisType = "AUTOMATIC",
            ApprovedAt = now.AddHours(-3),
            ApprovedBy = "Audit Console",
            ConsolidatedReportId = consolidated.Id,
            TotalChannels = 4,
            ValidChannels = 4,
            AvgRetentionDays = 78.0,
            IntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            AvgContinuityPercentage = 100.0,
            ChannelResults = new List<ChannelResultEntity>
            {
                new() { ChannelNumber = 1, TrackId = 101, ChannelName = "Acceso Principal", FirstClipDate = now.AddDays(-78), LastClipDate = now.AddMinutes(-3), RetentionDays = 78, ContinuityPercentage = 100, RecordedDays = 78, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true },
                new() { ChannelNumber = 2, TrackId = 201, ChannelName = "Caja / Atención", FirstClipDate = now.AddDays(-78), LastClipDate = now.AddMinutes(-3), RetentionDays = 78, ContinuityPercentage = 100, RecordedDays = 78, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true },
                new() { ChannelNumber = 3, TrackId = 301, ChannelName = "Pasillo Bóveda", FirstClipDate = now.AddDays(-78), LastClipDate = now.AddMinutes(-3), RetentionDays = 78, ContinuityPercentage = 100, RecordedDays = 78, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true },
                new() { ChannelNumber = 4, TrackId = 401, ChannelName = "Exterior Estacionamiento", FirstClipDate = now.AddDays(-78), LastClipDate = now.AddMinutes(-3), RetentionDays = 78, ContinuityPercentage = 100, RecordedDays = 78, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true }
            }
        };

        var runCenter = new AnalysisRunEntity
        {
            StoreId = "ST-002",
            StartTime = now.AddHours(-4),
            EndTime = now.AddHours(-3).AddMinutes(-55),
            Status = "Completed",
            ValidationStatus = "APROBADA",
            AnalysisType = "AUTOMATIC",
            ApprovedAt = now.AddHours(-3),
            ApprovedBy = "Audit Console",
            ConsolidatedReportId = consolidated.Id,
            TotalChannels = 2,
            ValidChannels = 2,
            AvgRetentionDays = 56.0,
            IntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            AvgContinuityPercentage = 98.0,
            ChannelResults = new List<ChannelResultEntity>
            {
                new() { ChannelNumber = 1, TrackId = 101, ChannelName = "Recepción", FirstClipDate = now.AddDays(-56), LastClipDate = now.AddMinutes(-5), RetentionDays = 56, ContinuityPercentage = 100, RecordedDays = 56, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.ActiveCycleBisection, IsApproved = true },
                new() { ChannelNumber = 2, TrackId = 201, ChannelName = "Patio Carga", FirstClipDate = now.AddDays(-56), LastClipDate = now.AddMinutes(-5), RetentionDays = 56, ContinuityPercentage = 96, RecordedDays = 54, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.ActiveCycleBisection, IsApproved = true }
            }
        };

        var runEast = new AnalysisRunEntity
        {
            StoreId = "ST-003",
            StartTime = now.AddHours(-3).AddMinutes(-30),
            EndTime = now.AddHours(-3).AddMinutes(-21),
            Status = "Completed",
            ValidationStatus = "APROBADA",
            AnalysisType = "AUTOMATIC",
            ApprovedAt = now.AddHours(-2).AddMinutes(-30),
            ApprovedBy = "Audit Console",
            ConsolidatedReportId = consolidated.Id,
            TotalChannels = 3,
            ValidChannels = 3,
            AvgRetentionDays = 62.3,
            IntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            AvgContinuityPercentage = 95.0,
            ChannelResults = new List<ChannelResultEntity>
            {
                new() { ChannelNumber = 1, TrackId = 101, ChannelName = "Portón Despacho", FirstClipDate = now.AddDays(-64), LastClipDate = now.AddMinutes(-4), RetentionDays = 64, ContinuityPercentage = 100, RecordedDays = 64, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.ActiveCycleBisection, IsApproved = true },
                new() { ChannelNumber = 2, TrackId = 201, ChannelName = "Acceso Almacén", FirstClipDate = now.AddDays(-61), LastClipDate = now.AddDays(-2), RetentionDays = 59, ContinuityPercentage = 85, RecordedDays = 59, ContinuityStatus = ContinuityStatus.Stopped, DetectedGapsSummary = "Cámara sin señal actual desde hace 2 días", Status = ChannelStatus.RecordingStopped, MethodUsed = SearchMethods.BinarySearch, IsApproved = true },
                new() { ChannelNumber = 3, TrackId = 301, ChannelName = "Estantería Norte", FirstClipDate = now.AddDays(-64), LastClipDate = now.AddMinutes(-4), RetentionDays = 64, ContinuityPercentage = 100, RecordedDays = 64, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.ActiveCycleBisection, IsApproved = true }
            }
        };

        var runPending = new AnalysisRunEntity
        {
            StoreId = "ST-004",
            StartTime = now.AddMinutes(-45),
            EndTime = now.AddMinutes(-40),
            Status = "Completed",
            ValidationStatus = "PENDIENTE_REVISION",
            AnalysisType = "AUTOMATIC",
            TotalChannels = 2,
            ValidChannels = 2,
            AvgRetentionDays = 41.0,
            IntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            AvgContinuityPercentage = 100.0,
            ChannelResults = new List<ChannelResultEntity>
            {
                new() { ChannelNumber = 1, TrackId = 101, ChannelName = "Entrada Vehicular", FirstClipDate = now.AddDays(-41), LastClipDate = now.AddMinutes(-2), RetentionDays = 41, ContinuityPercentage = 100, RecordedDays = 41, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true },
                new() { ChannelNumber = 2, TrackId = 201, ChannelName = "Muelle 01", FirstClipDate = now.AddDays(-41), LastClipDate = now.AddMinutes(-2), RetentionDays = 41, ContinuityPercentage = 100, RecordedDays = 41, ContinuityStatus = ContinuityStatus.Continuous, Status = "OK", MethodUsed = SearchMethods.RangeSearchWide, IsApproved = true }
            }
        };

        context.AnalysisRuns.AddRange(runNorth, runCenter, runEast, runPending);

        var users = new List<NvrUserAccountEntity>
        {
            new() { StoreId = "ST-001", NvrUserId = 1, UserName = "admin", UserLevel = "Administrator", Priority = "high", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = true, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, IsAuthorized = true },
            new() { StoreId = "ST-001", NvrUserId = 2, UserName = "ops_monitor", UserLevel = "Operator", Priority = "normal", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = false, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, CreatedAtOnDevice = now.AddDays(-45), CreatedByDeviceUser = "Consola Central", CreatedFromIp = "192.168.10.5", IsAuthorized = true },
            new() { StoreId = "ST-001", NvrUserId = 3, UserName = "temp_support", UserLevel = "Viewer", Priority = "low", AllowedChannels = "1,2", AllowLive = true, AllowPlayback = true, AllowLogSearch = false, FirstDetectedAt = now.AddDays(-2), LastSeenAt = now, CreatedAtOnDevice = now.AddDays(-3).AddHours(-4), CreatedByDeviceUser = "admin", CreatedFromIp = "192.168.10.50", IsAuthorized = false, Notes = "Cuenta temporal detectada por auditoría de seguridad." },
            new() { StoreId = "ST-002", NvrUserId = 1, UserName = "admin", UserLevel = "Administrator", Priority = "high", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = true, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, IsAuthorized = true },
            new() { StoreId = "ST-002", NvrUserId = 2, UserName = "ops_monitor", UserLevel = "Operator", Priority = "normal", AllowedChannels = "*", AllowLive = true, AllowPlayback = false, AllowLogSearch = false, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, CreatedAtOnDevice = now.AddDays(-45), CreatedByDeviceUser = "Consola Central", CreatedFromIp = "192.168.10.5", IsAuthorized = true },
            new() { StoreId = "ST-003", NvrUserId = 1, UserName = "admin", UserLevel = "Administrator", Priority = "high", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = true, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, IsAuthorized = true },
            new() { StoreId = "ST-003", NvrUserId = 2, UserName = "guest_cam04", UserLevel = "Viewer", Priority = "low", AllowedChannels = "1,3", AllowLive = true, AllowPlayback = false, AllowLogSearch = false, FirstDetectedAt = now.AddHours(-6), LastSeenAt = now, CreatedAtOnDevice = null, CreatedByDeviceUser = null, CreatedFromIp = "192.168.10.88", IsAuthorized = false, Notes = "Cuenta detectada sin evento de alta en buffer circular del DVR." },
            new() { StoreId = "ST-004", NvrUserId = 1, UserName = "admin", UserLevel = "Administrator", Priority = "high", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = true, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, IsAuthorized = true },
            new() { StoreId = "ST-005", NvrUserId = 1, UserName = "admin", UserLevel = "Administrator", Priority = "high", AllowedChannels = "*", AllowLive = true, AllowPlayback = true, AllowLogSearch = true, FirstDetectedAt = now.AddDays(-45), LastSeenAt = now, IsAuthorized = true }
        };
        context.NvrUsers.AddRange(users);

        var alerts = new List<SecurityAlertEntity>
        {
            new()
            {
                StoreId = "ST-001",
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = "Usuario temporal 'temp_support' detectado en Sucursal Norte",
                Description = $"Se detectó el usuario temporal 'temp_support' con rol 'Viewer' en el NVR (192.168.10.11). Creación registrada en NVR el {now.AddDays(-3).AddHours(-4).ToLocalTime():dd/MM/yyyy HH:mm} por 'admin' desde IP 192.168.10.50.",
                DetectedAt = now.AddDays(-2),
                IsResolved = false
            },
            new()
            {
                StoreId = "ST-003",
                AlertType = "UNAUTHORIZED_USER",
                Severity = "CRITICAL",
                Title = "Usuario temporal 'guest_cam04' detectado en Almacén Este",
                Description = "Se detectó el usuario temporal 'guest_cam04' con rol 'Viewer' en el DVR (192.168.10.13). Conexión detectada desde IP 192.168.10.88 (fecha de creación ya no disponible en logs del grabador).",
                DetectedAt = now.AddHours(-6),
                IsResolved = false
            }
        };
        context.SecurityAlerts.AddRange(alerts);

        var sessions = new List<NvrUserSessionHistoryEntity>
        {
            new() { StoreId = "ST-001", UserName = "ops_monitor", UserLevel = "Operator", RemoteIp = "192.168.10.5", LoginTime = now.AddMinutes(-25), LastHeartbeatAt = now.AddMinutes(-1), DurationMinutes = 24, IsActive = true, CaptureSource = "ServerWorker24/7" },
            new() { StoreId = "ST-001", UserName = "temp_support", UserLevel = "Viewer", RemoteIp = "192.168.10.50", LoginTime = now.AddDays(-1), LogoutTime = now.AddDays(-1).AddMinutes(14), LastHeartbeatAt = now.AddDays(-1).AddMinutes(14), DurationMinutes = 14, IsActive = false, CaptureSource = "NvrLogAudit" },
            new() { StoreId = "ST-003", UserName = "guest_cam04", UserLevel = "Viewer", RemoteIp = "192.168.10.88", LoginTime = now.AddHours(-5), LogoutTime = now.AddHours(-4).AddMinutes(-52), LastHeartbeatAt = now.AddHours(-4).AddMinutes(-52), DurationMinutes = 8, IsActive = false, CaptureSource = "NvrLogAudit" }
        };
        context.NvrUserSessions.AddRange(sessions);

        await context.SaveChangesAsync(ct);
    }
}
