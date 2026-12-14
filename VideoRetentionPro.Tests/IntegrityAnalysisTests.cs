using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VideoRetentionPro.Application.Analysis;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using Xunit;

namespace VideoRetentionPro.Tests;

public class IntegrityAnalysisTests
{
    private readonly Mock<IHikvisionSearchService> _searchServiceMock;
    private readonly AppSettings _appSettings;
    private readonly RecordingIntegrityService _service;
    private readonly HttpClient _dummyHttpClient;

    public IntegrityAnalysisTests()
    {
        _searchServiceMock = new Mock<IHikvisionSearchService>();
        _appSettings = new AppSettings
        {
            AnalysisIntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            MaxDeepAuditDays = 60
        };
        _service = new RecordingIntegrityService(
            _searchServiceMock.Object,
            _appSettings,
            NullLogger<RecordingIntegrityService>.Instance);
        _dummyHttpClient = new HttpClient();
    }

    [Fact]
    public async Task EvaluateChannelIntegrityAsync_ActiveCamera_ReturnsContinuous()
    {
        // Arrange: la cámara grabó hoy hace 2 horas y tiene primer clip hace 30 días
        var now = DateTime.UtcNow;
        var firstClip = now.AddDays(-30);
        var recentClip = now.AddHours(-2);

        _searchServiceMock
            .Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(recentClip);

        _searchServiceMock
            .Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, recentClip));

        // Act
        var result = await _service.EvaluateChannelIntegrityAsync(
            _dummyHttpClient, 101, firstClip, IntegrityAnalysisMode.SmartContinuity, CancellationToken.None);

        // Assert
        result.RecommendedChannelStatus.Should().Be(ChannelStatus.OK);
        result.ContinuityPercentage.Should().Be(100.0);
        result.ContinuityStatus.Should().Be(ContinuityStatus.Continuous);
        result.EffectiveRetentionDays.Should().Be(30);
        result.DetectedGaps.Should().BeEmpty();
    }

    [Fact]
    public async Task EvaluateChannelIntegrityAsync_StoppedCamera_CalculatesRetentionUntilLastClip()
    {
        // Arrange: primer clip hace 120 días, pero dejó de grabar hace 60 días
        var now = DateTime.UtcNow;
        var firstClip = now.AddDays(-120);
        var stoppedDate = now.AddDays(-60);

        _searchServiceMock
            .Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stoppedDate);

        _searchServiceMock
            .Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, stoppedDate));

        // Act
        var result = await _service.EvaluateChannelIntegrityAsync(
            _dummyHttpClient, 101, firstClip, IntegrityAnalysisMode.SmartContinuity, CancellationToken.None);

        // Assert: la retención real NO debe ser 120 días contra hoy, sino ~60 días hasta que se detuvo
        result.EffectiveRetentionDays.Should().Be(60);
        result.RecommendedChannelStatus.Should().Be(ChannelStatus.RecordingStopped);
        result.ContinuityStatus.Should().Contain("Detenida");
    }

    [Fact]
    public async Task EvaluateChannelIntegrityAsync_CameraWithGaps_DetectsGapsAndLowersPercentage()
    {
        // Arrange: cámara activa pero con apagones intermedios
        var now = DateTime.UtcNow;
        var firstClip = now.AddDays(-30);
        var recentClip = now.AddHours(-1);

        _searchServiceMock
            .Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(recentClip);

        // Simulamos que algunos días no tienen video
        int callCount = 0;
        _searchServiceMock
            .Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                callCount++;
                bool hasVideo = (callCount % 3 != 0); // 1 de cada 3 checkpoints sin video
                return (hasVideo, hasVideo ? recentClip : null);
            });

        // Act
        var result = await _service.EvaluateChannelIntegrityAsync(
            _dummyHttpClient, 101, firstClip, IntegrityAnalysisMode.SmartContinuity, CancellationToken.None);

        // Assert
        result.ContinuityPercentage.Should().BeLessThan(100.0);
        result.DetectedGaps.Should().NotBeEmpty();
    }

    [Fact]
    public async Task EvaluateChannelIntegrityAsync_DeepAuditMode_EvaluatesDayByDay()
    {
        // Arrange: Modo auditoría profunda día a día en un lapso de 10 días
        var now = DateTime.UtcNow;
        var firstClip = now.AddDays(-10);
        var recentClip = now.AddHours(-1);

        _searchServiceMock
            .Setup(s => s.FindLatestRecordingAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(recentClip);

        int dayCounter = 0;
        _searchServiceMock
            .Setup(s => s.HasRecordingsInRangeAsync(It.IsAny<HttpClient>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                dayCounter++;
                // 8 días con video, 2 días sin video
                bool hasVideo = dayCounter <= 8;
                return (hasVideo, hasVideo ? recentClip : null);
            });

        // Act
        var result = await _service.EvaluateChannelIntegrityAsync(
            _dummyHttpClient, 101, firstClip, IntegrityAnalysisMode.DeepAudit, CancellationToken.None);

        // Assert
        result.SampledDays.Should().BeGreaterThanOrEqualTo(10);
        result.RecordedDays.Should().Be(8);
        result.EffectiveRetentionDays.Should().Be(8);
        result.ContinuityPercentage.Should().BeLessThan(100.0);
    }

    [Theory]
    [InlineData(IntegrityAnalysisMode.Fast, IntegrityAnalysisMode.DisplayFast)]
    [InlineData(IntegrityAnalysisMode.SmartContinuity, IntegrityAnalysisMode.DisplaySmartContinuity)]
    [InlineData(IntegrityAnalysisMode.DeepAudit, IntegrityAnalysisMode.DisplayDeepAudit)]
    public void IntegrityAnalysisMode_DisplayMapping_WorksBothWays(string mode, string display)
    {
        IntegrityAnalysisMode.ToDisplay(mode).Should().Be(display);
        IntegrityAnalysisMode.FromDisplay(display).Should().Be(mode);
    }
}
