using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VideoRetentionPro.Application.Configuration;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Presentation.Services;
using VideoRetentionPro.Presentation.ViewModels;
using Xunit;

namespace VideoRetentionPro.Tests;

public class SettingsViewModelTests
{
    private readonly SettingsViewModel _vm;
    private readonly AppSettingsManager _settingsManager;

    public SettingsViewModelTests()
    {
        var appSettings = new AppSettings
        {
            MonthsBack = 12,
            TargetRetentionDays = 30,
            TimeoutSeconds = 120,
            MaxRetries = 2,
            InterRequestDelayMs = 10,
            MaxDeepAuditDays = 60,
            MaxParallelStores = 4,
            MaxConnectionsPerServer = 2,
            NetworkCheckIntervalSeconds = 8,
            PingTimeoutMs = 3000,
            DefaultNvrPort = 80,
            AnalysisIntegrityMode = IntegrityAnalysisMode.SmartContinuity
        };

        _settingsManager = new AppSettingsManager(appSettings, NullLogger<AppSettingsManager>.Instance);
        var dialogServiceMock = new Mock<IDialogService>();
        var loggerFactoryMock = new NullLoggerFactory();
        var logger = NullLogger<SettingsViewModel>.Instance;

        _vm = new SettingsViewModel(_settingsManager, dialogServiceMock.Object, loggerFactoryMock, logger);
    }

    [Fact]
    public void SelectCategory_UpdatesSelectedCategoryIndex()
    {
        _vm.SelectedCategoryIndex.Should().Be(0);

        _vm.SelectCategoryCommand.Execute("2");
        _vm.SelectedCategoryIndex.Should().Be(2);

        _vm.SelectCategoryCommand.Execute("4");
        _vm.SelectedCategoryIndex.Should().Be(4);
    }

    [Fact]
    public void Stepper_MonthsBack_IncrementsAndDecrementsWithinBounds()
    {
        _vm.MonthsBack = 12;

        _vm.IncreaseMonthsBack();
        _vm.MonthsBack.Should().Be(13);

        _vm.DecreaseMonthsBack();
        _vm.MonthsBack.Should().Be(12);

        _vm.MonthsBack = 1;
        _vm.DecreaseMonthsBack();
        _vm.MonthsBack.Should().Be(1); // Mínimo respetado

        _vm.MonthsBack = 60;
        _vm.IncreaseMonthsBack();
        _vm.MonthsBack.Should().Be(60); // Máximo respetado
    }

    [Fact]
    public void Stepper_TargetRetentionDays_IncrementsAndDecrements()
    {
        _vm.TargetRetentionDays = 30;

        _vm.IncreaseTargetRetentionDays();
        _vm.TargetRetentionDays.Should().Be(31);

        _vm.DecreaseTargetRetentionDays();
        _vm.TargetRetentionDays.Should().Be(30);

        _vm.TargetRetentionDays = 1;
        _vm.DecreaseTargetRetentionDays();
        _vm.TargetRetentionDays.Should().Be(1);
    }

    [Fact]
    public void Stepper_TimeoutAndDelays_AdjustBySteps()
    {
        _vm.TimeoutSeconds = 120;
        _vm.IncreaseTimeoutSeconds();
        _vm.TimeoutSeconds.Should().Be(125);

        _vm.DecreaseTimeoutSeconds();
        _vm.TimeoutSeconds.Should().Be(120);

        _vm.InterRequestDelayMs = 20;
        _vm.IncreaseInterRequestDelayMs();
        _vm.InterRequestDelayMs.Should().Be(30);

        _vm.DecreaseInterRequestDelayMs();
        _vm.InterRequestDelayMs.Should().Be(20);

        _vm.PingTimeoutMs = 3000;
        _vm.IncreasePingTimeoutMs();
        _vm.PingTimeoutMs.Should().Be(3500);

        _vm.DecreasePingTimeoutMs();
        _vm.PingTimeoutMs.Should().Be(3000);
    }

    [Fact]
    public void SetIntegrityMode_SwitchesCardSelectionFlags()
    {
        _vm.SetIntegrityModeCommand.Execute("SmartContinuity");
        _vm.IsSmartContinuitySelected.Should().BeTrue();
        _vm.IsFastSelected.Should().BeFalse();
        _vm.IsDeepAuditSelected.Should().BeFalse();
        _vm.SelectedIntegrityMode.Should().Be(IntegrityAnalysisMode.DisplaySmartContinuity);

        _vm.SetIntegrityModeCommand.Execute("Fast");
        _vm.IsFastSelected.Should().BeTrue();
        _vm.IsSmartContinuitySelected.Should().BeFalse();
        _vm.IsDeepAuditSelected.Should().BeFalse();
        _vm.SelectedIntegrityMode.Should().Be(IntegrityAnalysisMode.DisplayFast);

        _vm.SetIntegrityModeCommand.Execute("DeepAudit");
        _vm.IsDeepAuditSelected.Should().BeTrue();
        _vm.IsFastSelected.Should().BeFalse();
        _vm.IsSmartContinuitySelected.Should().BeFalse();
        _vm.SelectedIntegrityMode.Should().Be(IntegrityAnalysisMode.DisplayDeepAudit);
    }
}
