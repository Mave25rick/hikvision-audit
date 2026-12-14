using System;
using System.IO;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.ValueObjects;
using Xunit;

namespace VideoRetentionPro.Tests;

public class AppSettingsManagerTests
{
    [Theory]
    [InlineData("DeepAudit", IntegrityAnalysisMode.DisplayDeepAudit)]
    [InlineData("deepaudit", IntegrityAnalysisMode.DisplayDeepAudit)]
    [InlineData("Auditoría Profunda (Día a Día)", IntegrityAnalysisMode.DisplayDeepAudit)]
    [InlineData("Auditoria Profunda (Dia a Dia)", IntegrityAnalysisMode.DisplayDeepAudit)]
    [InlineData("Fast", IntegrityAnalysisMode.DisplayFast)]
    [InlineData("fast", IntegrityAnalysisMode.DisplayFast)]
    [InlineData("Rápido (Antigüedad)", IntegrityAnalysisMode.DisplayFast)]
    [InlineData("SmartContinuity", IntegrityAnalysisMode.DisplaySmartContinuity)]
    [InlineData("Continuidad Inteligente (Recomendado)", IntegrityAnalysisMode.DisplaySmartContinuity)]
    [InlineData("", IntegrityAnalysisMode.DisplaySmartContinuity)]
    [InlineData(null, IntegrityAnalysisMode.DisplaySmartContinuity)]
    public void IntegrityAnalysisMode_ToDisplay_ResolvesCorrectly(string? input, string expectedDisplay)
    {
        var result = IntegrityAnalysisMode.ToDisplay(input);
        result.Should().Be(expectedDisplay);
    }

    [Theory]
    [InlineData(IntegrityAnalysisMode.DisplayDeepAudit, IntegrityAnalysisMode.DeepAudit)]
    [InlineData("Auditoria Profunda (Dia a Dia)", IntegrityAnalysisMode.DeepAudit)]
    [InlineData("DeepAudit", IntegrityAnalysisMode.DeepAudit)]
    [InlineData("deepaudit", IntegrityAnalysisMode.DeepAudit)]
    [InlineData(IntegrityAnalysisMode.DisplayFast, IntegrityAnalysisMode.Fast)]
    [InlineData("Fast", IntegrityAnalysisMode.Fast)]
    [InlineData(IntegrityAnalysisMode.DisplaySmartContinuity, IntegrityAnalysisMode.SmartContinuity)]
    [InlineData("SmartContinuity", IntegrityAnalysisMode.SmartContinuity)]
    [InlineData("", IntegrityAnalysisMode.SmartContinuity)]
    [InlineData(null, IntegrityAnalysisMode.SmartContinuity)]
    public void IntegrityAnalysisMode_FromDisplay_ResolvesCorrectly(string? input, string expectedCode)
    {
        var result = IntegrityAnalysisMode.FromDisplay(input);
        result.Should().Be(expectedCode);
    }

    [Fact]
    public void AppSettingsManager_SaveSettings_UpdatesMemoryAndTriggersEvent()
    {
        var initialSettings = new AppSettings
        {
            AnalysisIntegrityMode = IntegrityAnalysisMode.SmartContinuity,
            MaxDeepAuditDays = 60
        };

        var manager = new AppSettingsManager(initialSettings, NullLogger<AppSettingsManager>.Instance);

        AppSettings? eventPayload = null;
        manager.SettingsChanged += (_, s) => eventPayload = s;

        var updated = new AppSettings
        {
            MonthsBack = 12,
            TargetRetentionDays = 30,
            SkipNoVideo = true,
            TimeoutSeconds = 120,
            MaxRetries = 2,
            MaxParallelStores = 4,
            InterRequestDelayMs = 10,
            MaxConnectionsPerServer = 2,
            EnableNetworkMonitor = true,
            NetworkCheckIntervalSeconds = 8,
            PingTimeoutMs = 3000,
            DefaultNvrUsername = "admin",
            DefaultNvrPort = 80,
            DefaultExportPath = "",
            AnalysisIntegrityMode = IntegrityAnalysisMode.DeepAudit,
            MaxDeepAuditDays = 120
        };

        var saved = manager.SaveSettings(updated);

        saved.Should().BeTrue();
        manager.CurrentSettings.AnalysisIntegrityMode.Should().Be(IntegrityAnalysisMode.DeepAudit);
        manager.CurrentSettings.MaxDeepAuditDays.Should().Be(120);
        eventPayload.Should().NotBeNull();
        eventPayload!.AnalysisIntegrityMode.Should().Be(IntegrityAnalysisMode.DeepAudit);
        eventPayload.MaxDeepAuditDays.Should().Be(120);
    }
}
