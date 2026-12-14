using VideoRetentionPro.Infrastructure.Hikvision.Parsing;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;
using System;
using System.Collections.Generic;

namespace VideoRetentionPro.Tests;

public class XmlParserTests
{
    private readonly HikvisionXmlParser _parser;
    private readonly Mock<ILogger<HikvisionXmlParser>> _loggerMock;

    public XmlParserTests()
    {
        _loggerMock = new Mock<ILogger<HikvisionXmlParser>>();
        _parser = new HikvisionXmlParser(_loggerMock.Object);
    }

    [Fact]
    public void ParseMainVideoTracks_RecordTracks_ShouldParseCorrectly()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <TrackList>
                <Track>
                    <id>1</id>
                    <trackName>Track 1</trackName>
                </Track>
                <Track>
                    <id>2</id>
                    <trackName>Track 2</trackName>
                </Track>
            </TrackList>";
        string endpoint = "/ISAPI/ContentMgmt/record/tracks";

        // Act
        var results = _parser.ParseMainVideoTracks(xml, endpoint);

        // Assert
        results.Should().NotBeEmpty();
        results.Should().Contain(101);
        results.Should().Contain(201);
    }

    [Fact]
    public void ParseMainVideoTracks_StreamingChannels_ShouldParseOnlyEnabledMainStreams()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <StreamingChannelList>
                <StreamingChannel>
                    <id>101</id>
                    <enabled>true</enabled>
                </StreamingChannel>
                <StreamingChannel>
                    <id>102</id>
                    <enabled>true</enabled>
                </StreamingChannel>
                <StreamingChannel>
                    <id>201</id>
                    <enabled>false</enabled>
                </StreamingChannel>
            </StreamingChannelList>";
        string endpoint = "/ISAPI/Streaming/channels";

        // Act
        var results = _parser.ParseMainVideoTracks(xml, endpoint);

        // Assert
        results.Should().HaveCount(1);
        results.Should().Contain(101);
        results.Should().NotContain(102); // Not a main stream (ends in 02)
        results.Should().NotContain(201); // Disabled
    }

    [Fact]
    public void ParseSearchResponse_ValidResponse_ShouldReturnDate()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <CMSearchResult xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <searchID>123</searchID>
                <responseStatusStrg>OK</responseStatusStrg>
                <numOfMatches>1</numOfMatches>
                <matchList>
                    <searchMatchItem>
                        <startTime>2024-01-01T12:00:00Z</startTime>
                        <endTime>2024-01-01T13:00:00Z</endTime>
                    </searchMatchItem>
                </matchList>
            </CMSearchResult>";

        // Act
        var (success, date) = _parser.ParseSearchResponse(xml);

        // Assert
        success.Should().BeTrue();
        date.Should().NotBeNull();
        date?.Year.Should().Be(2024);
        date?.Month.Should().Be(1);
        date?.Day.Should().Be(1);
    }

    [Fact]
    public void ParseSearchResponse_NoMatches_ShouldReturnNullDate()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <CMSearchResult xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <numOfMatches>0</numOfMatches>
                <matchList></matchList>
            </CMSearchResult>";

        // Act
        var (success, date) = _parser.ParseSearchResponse(xml);

        // Assert
        success.Should().BeTrue();
        date.Should().BeNull();
    }

    [Fact]
    public void ParseDisabledVideoChannels_ShouldIdentifyNoVideo()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <VideoInputChannelList>
                <VideoInputChannel>
                    <id>1</id>
                    <resDesc>1920*1080P</resDesc>
                </VideoInputChannel>
                <VideoInputChannel>
                    <id>2</id>
                    <resDesc>NO VIDEO</resDesc>
                </VideoInputChannel>
            </VideoInputChannelList>";

        // Act
        var results = _parser.ParseDisabledVideoChannels(xml);

        // Assert
        results.Should().HaveCount(2);
        results[1].Should().BeFalse(); // ID 1 has video
        results[2].Should().BeTrue();  // ID 2 has NO VIDEO
    }

    [Fact]
    public void ParseChannelNames_ShouldExtractCustomNames()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <VideoInputChannelList>
                <VideoInputChannel>
                    <id>1</id>
                    <name>Entrada Principal</name>
                </VideoInputChannel>
                <VideoInputChannel>
                    <id>2</id>
                    <name>Camera 02</name> 
                </VideoInputChannel>
            </VideoInputChannelList>";

        // Act
        var results = _parser.ParseChannelNames(xml);

        // Assert
        results.Should().ContainKey(1);
        results[1].Should().Be("Entrada Principal");
        results.Should().NotContainKey(2); // Should ignore default 'Camera 02'
    }

    [Fact]
    public void BuildSearchRequestXml_ShouldGenerateValidXml()
    {
        // Arrange
        int trackId = 101;
        DateTime start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime end = new DateTime(2024, 1, 1, 1, 0, 0, DateTimeKind.Utc);

        // Act
        var xml = _parser.BuildSearchRequestXml(trackId, start, end, false, false);

        // Assert
        xml.Should().Contain("<trackID>101</trackID>");
        xml.Should().Contain("<startTime>2024-01-01T00:00:00Z</startTime>");
        xml.Should().Contain("<endTime>2024-01-01T01:00:00Z</endTime>");
        xml.Should().Contain("CMSearchDescription");
    }

    [Fact]
    public void ParseUsers_ShouldExtractUserList()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <UserList>
                <User>
                    <id>1</id>
                    <userName>admin</userName>
                    <userLevel>Administrator</userLevel>
                </User>
                <User>
                    <id>2</id>
                    <userName>operator</userName>
                    <userLevel>Operator</userLevel>
                </User>
            </UserList>";

        // Act
        var results = _parser.ParseUsers(xml);

        // Assert
        results.Should().HaveCount(2);
        results[0].UserName.Should().Be("admin");
        results[1].UserName.Should().Be("operator");
    }

    [Fact]
    public void ParseSessions_ShouldExtractOnlineSessions()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <OnlineUserList>
                <OnlineUser>
                    <id>1</id>
                    <userName>admin</userName>
                    <clientAddress>192.168.1.50</clientAddress>
                </OnlineUser>
            </OnlineUserList>";

        // Act
        var results = _parser.ParseSessions(xml);

        // Assert
        results.Should().HaveCount(1);
        results[0].UserName.Should().Be("admin");
        results[0].IpAddress.Should().Be("192.168.1.50");
    }

    [Theory]
    [InlineData(@"<?xml version=""1.0"" encoding=""UTF-8""?><sessionInformationList version=""2.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema""></sessionInformationList>", true)]
    [InlineData(@"<?xml version=""1.0"" encoding=""UTF-8""?><OnlineUserList><OnlineUser><id>1</id></OnlineUser></OnlineUserList>", true)]
    [InlineData(@"<?xml version=""1.0"" encoding=""UTF-8""?><userList version=""2.0""></userList>", true)]
    [InlineData(@"<?xml version=""1.0"" encoding=""UTF-8""?><ResponseStatus><statusCode>4</statusCode><statusString>Invalid Operation</statusString></ResponseStatus>", false)]
    [InlineData(@"<html><body>404 Not Found</body></html>", false)]
    [InlineData(@"", false)]
    [InlineData(null, false)]
    public void IsSessionListResponse_ShouldIdentifyValidSessionXml(string? xml, bool expected)
    {
        var result = _parser.IsSessionListResponse(xml!);
        result.Should().Be(expected);
    }

    [Fact]
    public void ParseHddStatus_HddList_ShouldParseStatusAndCapacity()
    {
        // Arrange (formato de /ISAPI/ContentMgmt/Storage/hdd)
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <hddList xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hdd>
                    <id>1</id>
                    <hddName>hdde</hddName>
                    <hddType>SATA</hddType>
                    <status>ok</status>
                    <capacity>1907729</capacity>
                    <freeSpace>15360</freeSpace>
                    <property>RW</property>
                </hdd>
                <hdd>
                    <id>2</id>
                    <hddName>hddf</hddName>
                    <hddType>SATA</hddType>
                    <status>unformatted</status>
                    <capacity>0</capacity>
                    <freeSpace>0</freeSpace>
                    <property>RW</property>
                </hdd>
            </hddList>";

        // Act
        var results = _parser.ParseHddStatus(xml);

        // Assert
        results.Should().HaveCount(2);
        results[0].Id.Should().Be("1");
        results[0].Status.Should().Be("ok");
        results[0].StatusDisplay.Should().Be("OK");
        results[0].CapacityMb.Should().Be(1907729);
        results[0].FreeSpaceMb.Should().Be(15360);
        results[0].UsedPercent.Should().BeGreaterThan(99); // casi lleno
        results[1].StatusDisplay.Should().Be("Sin formatear");
    }

    [Fact]
    public void ParseHddStatus_WithPowerOnTime_ShouldComputeUsageDays()
    {
        // Arrange: 26280 horas de encendido => 1095 días (~3 años)
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <hddList xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hdd>
                    <id>1</id>
                    <hddName>hdde</hddName>
                    <status>ok</status>
                    <capacity>2000000</capacity>
                    <freeSpace>500000</freeSpace>
                    <powerOnTime>26280</powerOnTime>
                </hdd>
            </hddList>";

        // Act
        var results = _parser.ParseHddStatus(xml);

        // Assert
        results.Should().HaveCount(1);
        results[0].PowerOnHours.Should().Be(26280);
        results[0].UsageDays.Should().Be(1095);
        results[0].UsageDaysDisplay.Should().Be("1095 días");
    }

    [Fact]
    public void ParseHddStatus_WithoutPowerOnTime_ShouldShowNotAvailable()
    {
        // Arrange: sin campo de horas de encendido
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <hddList xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hdd>
                    <id>1</id>
                    <status>ok</status>
                    <capacity>2000000</capacity>
                    <freeSpace>500000</freeSpace>
                </hdd>
            </hddList>";

        // Act
        var results = _parser.ParseHddStatus(xml);

        // Assert
        results[0].UsageDays.Should().BeNull();
        results[0].UsageDaysDisplay.Should().Be("N/D");
    }

    [Fact]
    public void ParseSmartPowerOnHours_AttributeList_ShouldReadRawValueOfId9()
    {
        // Arrange: formato típico de /ISAPI/ContentMgmt/Storage/hdd/{id}/smart
        // El atributo id=9 (Power_On_Hours) lleva las horas en <rawValue>.
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <HddSmart xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hddNo>1</hddNo>
                <temperature>34</temperature>
                <attributeList>
                    <attribute>
                        <id>9</id>
                        <name>Power_On_Hours</name>
                        <value>93</value>
                        <rawValue>26280</rawValue>
                    </attribute>
                    <attribute>
                        <id>194</id>
                        <name>Temperature_Celsius</name>
                        <rawValue>34</rawValue>
                    </attribute>
                </attributeList>
            </HddSmart>";

        // Act
        var hours = _parser.ParseSmartPowerOnHours(xml);

        // Assert
        hours.Should().Be(26280);
    }

    [Fact]
    public void ParseSmartPowerOnHours_DirectElement_ShouldBeParsed()
    {
        // Arrange: firmware que expone las horas como elemento directo.
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <HddSmart xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hddNo>1</hddNo>
                <powerOnHours>12000</powerOnHours>
            </HddSmart>";

        // Act
        var hours = _parser.ParseSmartPowerOnHours(xml);

        // Assert
        hours.Should().Be(12000);
    }

    [Fact]
    public void ParseSmartPowerOnHours_WithoutData_ShouldReturnNull()
    {
        // Arrange: SMART sin el atributo de horas de encendido.
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <HddSmart xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hddNo>1</hddNo>
                <attributeList>
                    <attribute><id>194</id><name>Temperature_Celsius</name><rawValue>34</rawValue></attribute>
                </attributeList>
            </HddSmart>";

        // Act
        var hours = _parser.ParseSmartPowerOnHours(xml);

        // Assert
        hours.Should().BeNull();
    }

    [Fact]
    public void ParseDeviceInfo_ShouldExtractSerialAndModel()
    {
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <DeviceInfo xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <deviceName>Grabador Tienda 1</deviceName>
                <deviceID>abc-123</deviceID>
                <model>DS-7608NI-K2</model>
                <serialNumber>DS7608NI0120200101AAWR123456789</serialNumber>
                <macAddress>44:19:b7:aa:bb:cc</macAddress>
                <firmwareVersion>V4.30.005</firmwareVersion>
                <hardwareVersion>0x0</hardwareVersion>
                <deviceType>NVR</deviceType>
            </DeviceInfo>";

        var info = _parser.ParseDeviceInfo(xml);

        info.Model.Should().Be("DS-7608NI-K2");
        info.SerialNumber.Should().Be("DS7608NI0120200101AAWR123456789");
        info.FirmwareVersion.Should().Be("V4.30.005");
        info.MacAddress.Should().Be("44:19:b7:aa:bb:cc");
        info.DeviceType.Should().Be("NVR");
    }

    [Fact]
    public void ParseInputProxyCameras_ShouldExtractIpCameras()
    {
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <InputProxyChannelList xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <InputProxyChannel>
                    <id>1</id>
                    <name>Entrada Principal</name>
                    <sourceInputPortDescriptor>
                        <ipAddress>192.168.1.64</ipAddress>
                        <managePortNo>8000</managePortNo>
                        <serialNumber>CAM123456</serialNumber>
                        <model>DS-2CD2042WD</model>
                        <firmwareVersion>V5.5.0</firmwareVersion>
                    </sourceInputPortDescriptor>
                </InputProxyChannel>
                <InputProxyChannel>
                    <id>2</id>
                    <name>Caja 1</name>
                    <sourceInputPortDescriptor>
                        <ipAddress>192.168.1.65</ipAddress>
                    </sourceInputPortDescriptor>
                </InputProxyChannel>
            </InputProxyChannelList>";

        var cameras = _parser.ParseInputProxyCameras(xml);

        cameras.Should().HaveCount(2);
        cameras[0].ChannelNumber.Should().Be(1);
        cameras[0].CameraType.Should().Be("IP");
        cameras[0].Name.Should().Be("Entrada Principal");
        cameras[0].IpAddress.Should().Be("192.168.1.64");
        cameras[0].Model.Should().Be("DS-2CD2042WD");
        cameras[0].SerialNumber.Should().Be("CAM123456");
        cameras[1].IpAddress.Should().Be("192.168.1.65");
        cameras[1].SerialNumber.Should().BeEmpty();
    }

    [Fact]
    public void ParseSmartDiskDetails_ShouldExtractSerialModelAndHours()
    {
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <HddSmart xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hddNo>1</hddNo>
                <modelName>WDC WD40PURZ</modelName>
                <serialNum>WD-WCC7K1234567</serialNum>
                <attributeList>
                    <attribute><id>9</id><name>Power_On_Hours</name><rawValue>26280</rawValue></attribute>
                </attributeList>
            </HddSmart>";

        var (hours, serial, model) = _parser.ParseSmartDiskDetails(xml);

        hours.Should().Be(26280);
        serial.Should().Be("WD-WCC7K1234567");
        model.Should().Be("WDC WD40PURZ");
    }

    [Fact]
    public void ParseHddStatus_StorageWrapper_ShouldStillFindDisks()
    {
        // Arrange (formato de /ISAPI/ContentMgmt/Storage con hddList anidado)
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <Storage xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <hddList>
                    <hdd>
                        <id>1</id>
                        <hddName>hdde</hddName>
                        <status>ok</status>
                        <capacity>2000000</capacity>
                        <freeSpace>1000000</freeSpace>
                    </hdd>
                </hddList>
            </Storage>";

        // Act
        var results = _parser.ParseHddStatus(xml);

        // Assert
        results.Should().HaveCount(1);
        results[0].UsedPercent.Should().Be(50);
    }

    [Fact]
    public void ParseInputProxyCameras_ShouldFilterEmptySlotsWithoutIpOrHardwareInfo()
    {
        // Arrange: canal 1 configurado con IP, canal 2 slot vacío con nombre por defecto y 0.0.0.0, canal 3 slot vacío sin IP
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
            <InputProxyChannelList xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <InputProxyChannel>
                    <id>1</id>
                    <name>Caja 1</name>
                    <sourceInputPortDescriptor>
                        <ipAddress>192.168.1.100</ipAddress>
                    </sourceInputPortDescriptor>
                </InputProxyChannel>
                <InputProxyChannel>
                    <id>2</id>
                    <name>IPCamera 02</name>
                    <sourceInputPortDescriptor>
                        <ipAddress>0.0.0.0</ipAddress>
                    </sourceInputPortDescriptor>
                </InputProxyChannel>
                <InputProxyChannel>
                    <id>3</id>
                    <name>Camera 03</name>
                </InputProxyChannel>
            </InputProxyChannelList>";

        // Act
        var cameras = _parser.ParseInputProxyCameras(xml);

        // Assert: solo canal 1 debe ser retornado, canales 2 y 3 deben ser filtrados como vacíos
        cameras.Should().HaveCount(1);
        cameras[0].ChannelNumber.Should().Be(1);
        cameras[0].Name.Should().Be("Caja 1");
    }

    [Theory]
    [InlineData("Camera 01", 1, true)]
    [InlineData("Camera 1", 1, true)]
    [InlineData("Canal 05", 5, true)]
    [InlineData("Channel 02", 2, true)]
    [InlineData("IPCamera 03", 3, true)]
    [InlineData("IP Camera 04", 4, true)]
    [InlineData("Caja 1", 1, false)]
    [InlineData("Entrada Principal", 2, false)]
    [InlineData("Pasillo Almacén", 3, false)]
    public void IsDefaultChannelName_ShouldIdentifyGenericNamesCorrectly(string name, int channelId, bool expected)
    {
        bool result = HikvisionXmlParser.IsDefaultChannelName(name, channelId);
        result.Should().Be(expected);
    }

    [Fact]
    public void ParseUserPermissions_ShouldExtractChannelsAndPrivilegesAccurately()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
            <UserPermissionList version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <UserPermission>
                    <id>1</id>
                    <userID>1</userID>
                    <userType>admin</userType>
                    <remotePermission>
                        <preview>true</preview>
                        <playBack>true</playBack>
                        <logOrStateCheck>true</logOrStateCheck>
                        <videoChannelPermissionList>
                            <videoChannelPermission><id>1</id><preview>true</preview><playBack>true</playBack></videoChannelPermission>
                            <videoChannelPermission><id>2</id><preview>true</preview><playBack>true</playBack></videoChannelPermission>
                        </videoChannelPermissionList>
                    </remotePermission>
                </UserPermission>
                <UserPermission>
                    <id>2</id>
                    <userID>2</userID>
                    <userType>operator</userType>
                    <remotePermission>
                        <preview>true</preview>
                        <playBack>true</playBack>
                        <logOrStateCheck>false</logOrStateCheck>
                        <videoChannelPermissionList>
                            <videoChannelPermission><id>1</id><preview>true</preview><playBack>true</playBack></videoChannelPermission>
                            <videoChannelPermission><id>2</id><preview>false</preview><playBack>false</playBack></videoChannelPermission>
                        </videoChannelPermissionList>
                    </remotePermission>
                </UserPermission>
            </UserPermissionList>";

        // Act
        var result = _parser.ParseUserPermissions(xml);

        // Assert
        result.Should().HaveCount(2);
        result["1"].AllowedChannels.Should().Be("*");
        result["1"].AllowLive.Should().BeTrue();
        result["1"].AllowLogSearch.Should().BeTrue();

        result["2"].AllowedChannels.Should().Be("1");
        result["2"].AllowLive.Should().BeTrue();
        result["2"].AllowPlayback.Should().BeTrue();
        result["2"].AllowLogSearch.Should().BeFalse();
    }

    [Fact]
    public void BuildLogSearchXml_ShouldEnforceHikvisionDomainPrefix()
    {
        // Arrange & Act
        var xml = _parser.BuildLogSearchXml(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow, "log.operation", 100);

        // Assert
        xml.Should().Contain("<metaId>log.hikvision.com/operation</metaId>");
        xml.Should().NotContain("<metaId>log.operation</metaId>");
        xml.Should().Contain("<CMSearchDescription");
    }

    [Fact]
    public void ParseSecurityLogs_ShouldParseHikvisionStartDateTimeAndMetaIdOperation()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
            <CMSearchResult version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <matchList>
                    <searchMatchItem>
                        <logDescriptor>
                            <metaId>log.hikvision.com/Operation/remoteLogin</metaId>
                            <StartDateTime>2026-09-08T12:30:00Z</StartDateTime>
                            <userName>admin</userName>
                            <ipAddress>192.168.1.20</ipAddress>
                        </logDescriptor>
                    </searchMatchItem>
                </matchList>
            </CMSearchResult>";

        // Act
        var logs = _parser.ParseSecurityLogs(xml);

        // Assert
        logs.Should().HaveCount(1);
        logs[0].UserName.Should().Be("admin");
        logs[0].RemoteIp.Should().Be("192.168.1.20");
        logs[0].MinorType.Should().Be("remoteLogin");
        logs[0].MajorType.Should().Be("Operation");
        logs[0].Details.Should().Be("Inicio de Sesión Remoto");
        logs[0].Timestamp.Day.Should().Be(8);
        logs[0].Timestamp.Hour.Should().Be(12);
    }

    [Fact]
    public void ParseSecurityLogs_ShouldExtractForensicPlaybackBackupAndChannelActivity()
    {
        // Arrange
        string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
            <CMSearchResult version=""1.0"" xmlns=""http://www.hikvision.com/ver20/XMLSchema"">
                <matchList>
                    <searchMatchItem>
                        <logDescriptor>
                            <metaId>log.hikvision.com/Operation/remotePlayByTime</metaId>
                            <StartDateTime>2026-11-16T14:15:00Z</StartDateTime>
                            <userName>Usuario22</userName>
                            <ipAddress>192.168.1.35</ipAddress>
                            <localId>4</localId>
                        </logDescriptor>
                    </searchMatchItem>
                    <searchMatchItem>
                        <logDescriptor>
                            <metaId>log.hikvision.com/Operation/remoteBackup</metaId>
                            <StartDateTime>2026-11-16T14:20:00Z</StartDateTime>
                            <userName>Usuario22</userName>
                            <ipAddress>192.168.1.35</ipAddress>
                            <localId>4</localId>
                        </logDescriptor>
                    </searchMatchItem>
                </matchList>
            </CMSearchResult>";

        // Act
        var logs = _parser.ParseSecurityLogs(xml);

        // Assert
        logs.Should().HaveCount(2);
        logs[0].UserName.Should().Be("Usuario22");
        logs[0].RemoteIp.Should().Be("192.168.1.35");
        logs[0].MinorType.Should().Be("remotePlayByTime");
        logs[0].Details.Should().Contain("Playback");
        logs[0].Details.Should().Contain("Cámara/Canal 04");

        logs[1].MinorType.Should().Be("remoteBackup");
        logs[1].Details.Should().Contain("Descarga");
        logs[1].Details.Should().Contain("Cámara/Canal 04");
    }
}

