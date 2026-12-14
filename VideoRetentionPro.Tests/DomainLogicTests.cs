using VideoRetentionPro.Domain.Validation;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.Entities;
using FluentAssertions;
using Xunit;
using System;

namespace VideoRetentionPro.Tests;

public class DomainLogicTests
{
    [Theory]
    [InlineData(0, RetentionCategory.LessThanWeek)]
    [InlineData(6, RetentionCategory.LessThanWeek)]
    [InlineData(7, RetentionCategory.OneToFourWeeks)]
    [InlineData(29, RetentionCategory.OneToFourWeeks)]
    [InlineData(30, RetentionCategory.OneToThreeMonths)]
    [InlineData(89, RetentionCategory.OneToThreeMonths)]
    [InlineData(90, RetentionCategory.ThreeToSixMonths)]
    [InlineData(179, RetentionCategory.ThreeToSixMonths)]
    [InlineData(180, RetentionCategory.SixToTwelveMonths)]
    [InlineData(364, RetentionCategory.SixToTwelveMonths)]
    [InlineData(365, RetentionCategory.OneToTwoYears)]
    [InlineData(729, RetentionCategory.OneToTwoYears)]
    [InlineData(730, RetentionCategory.MoreThanTwoYears)]
    [InlineData(5000, RetentionCategory.MoreThanTwoYears)]
    public void GetCategory_ShouldReturnCorrectString(int days, string expectedCategory)
    {
        // Act
        var result = RetentionCategory.GetCategory(days);

        // Assert
        result.Should().Be(expectedCategory);
    }

    [Fact]
    public void IsValidRecordingDate_FutureDate_ShouldReturnFalse()
    {
        // Arrange
        var futureDate = DateTime.UtcNow.AddDays(2);

        // Act
        var result = RetentionValidation.IsValidRecordingDate(futureDate);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsValidRecordingDate_OldDate_ShouldReturnFalse()
    {
        // Arrange
        var oldDate = new DateTime(1999, 12, 31);

        // Act
        var result = RetentionValidation.IsValidRecordingDate(oldDate);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsValidRecordingDate_ValidDate_ShouldReturnTrue()
    {
        // Arrange
        var validDate = new DateTime(2024, 1, 1);

        // Act
        var result = RetentionValidation.IsValidRecordingDate(validDate);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void InputValidator_ValidateStore_ValidStore_ShouldReturnTrue()
    {
        // Arrange
        var store = new StoreEntity
        {
            Id = "TEST",
            Name = "Test Store",
            Ip = "192.168.1.1",
            Username = "admin",
            Password = "password"
        };

        // Act
        var (isValid, error) = InputValidator.ValidateStore(store);

        // Assert
        isValid.Should().BeTrue();
        error.Should().BeNullOrEmpty();
    }

    [Fact]
    public void InputValidator_ValidateStore_MissingName_ShouldReturnFalse()
    {
        // Arrange
        var store = new StoreEntity
        {
            Id = "TEST",
            Name = "",
            Ip = "192.168.1.1"
        };

        // Act
        var (isValid, error) = InputValidator.ValidateStore(store);

        // Assert
        isValid.Should().BeFalse();
        error.Should().Contain("nombre");
    }

    [Fact]
    public void ManualChannelResult_UncheckingHasRecording_ShouldSetStatusToNoVideo()
    {
        // Arrange
        var channel = new VideoRetentionPro.Domain.DTOs.ManualChannelResult
        {
            Status = "OK",
            HasRecording = true
        };

        // Act
        channel.HasRecording = false;

        // Assert
        channel.Status.Should().Be("NO VIDEO");
    }

    [Fact]
    public void ManualChannelResult_CheckingHasRecording_ShouldSetStatusToOK()
    {
        // Arrange
        var channel = new VideoRetentionPro.Domain.DTOs.ManualChannelResult
        {
            Status = "NO VIDEO",
            HasRecording = false
        };

        // Act
        channel.HasRecording = true;

        // Assert
        channel.Status.Should().Be("OK");
    }

    [Fact]
    public void ManualChannelResult_SettingStatusToNoVideo_ShouldUncheckHasRecording()
    {
        // Arrange
        var channel = new VideoRetentionPro.Domain.DTOs.ManualChannelResult
        {
            Status = "OK",
            HasRecording = true
        };

        // Act
        channel.Status = "NO VIDEO";

        // Assert
        channel.HasRecording.Should().BeFalse();
    }

    [Fact]
    public void AnalysisReviewItemDto_IsSelectedProperty_ShouldNotifyChanges()
    {
        // Arrange
        var dto = new VideoRetentionPro.Domain.DTOs.AnalysisReviewItemDto
        {
            AnalysisId = 1,
            StoreName = "Tienda Prueba",
            IsSelected = false
        };

        bool propertyChangedRaised = false;
        dto.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(dto.IsSelected))
            {
                propertyChangedRaised = true;
            }
        };

        // Act
        dto.IsSelected = true;

        // Assert
        dto.IsSelected.Should().BeTrue();
        propertyChangedRaised.Should().BeTrue();
    }

    [Fact]
    public void StoreEntity_DisabledForAnalysis_CanStillBeOnlineWithActiveSessions()
    {
        // Arrange
        var store = new StoreEntity
        {
            Id = "STORE01",
            Name = "Tienda 01",
            Ip = "192.168.1.100",
            Enabled = false, // Desmarcada para análisis de retención
            IsOnline = true,
            ActiveSessionCount = 3,
            LastOnlineCheck = DateTime.UtcNow
        };

        // Assert: El grabador puede estar online y reportar sesiones aunque esté desmarcado para análisis
        store.Enabled.Should().BeFalse();
        store.IsOnline.Should().BeTrue();
        store.ActiveSessionCount.Should().Be(3);
    }

    [Fact]
    public void Inventory_ManualEditRecord_ShouldHoldUpdatedAssetMetadata()
    {
        // Arrange
        var edit = new VideoRetentionPro.Application.Inventory.ManualEdit(
            Id: "CAM-01",
            Serial: "SN123456789",
            Model: "DS-2CD2143G0-I",
            Notes: "Placa Activo Fijo: AF-99882. Ubicación: Caja 1");

        // Assert
        edit.Id.Should().Be("CAM-01");
        edit.Serial.Should().Be("SN123456789");
        edit.Model.Should().Be("DS-2CD2143G0-I");
        edit.Notes.Should().Contain("AF-99882");
    }

    [Fact]
    public void CameraInventoryEntity_Defaults_ShouldHaveCorrectInitialState()
    {
        // Arrange
        var camera = new CameraInventoryEntity
        {
            StoreId = "ST01",
            ChannelNumber = 1,
            ChannelName = "Caja Principal",
            SerialNumber = "SN-CAM-001"
        };

        // Assert
        camera.CameraType.Should().Be("Unknown");
        camera.IsCurrentlyDetected.Should().BeTrue();
        camera.IsRetired.Should().BeFalse();
        camera.IsOnline.Should().BeTrue();
    }

    [Fact]
    public void AppSettings_SkipNoVideo_ShouldBeTrueByDefault()
    {
        // Arrange & Act
        var settings = new VideoRetentionPro.Domain.ValueObjects.AppSettings();

        // Assert
        settings.SkipNoVideo.Should().BeTrue();
    }

    [Fact]
    public void AppSettings_OperationalDefaults_ShouldBeConfiguredCorrectly()
    {
        // Arrange & Act
        var settings = new VideoRetentionPro.Domain.ValueObjects.AppSettings();

        // Assert
        settings.TargetRetentionDays.Should().Be(30);
        settings.EnableNetworkMonitor.Should().BeTrue();
        settings.PingTimeoutMs.Should().Be(3000);
        settings.DefaultNvrUsername.Should().Be("admin");
        settings.DefaultNvrPort.Should().Be(80);
        settings.DefaultExportPath.Should().BeEmpty();
    }
}

