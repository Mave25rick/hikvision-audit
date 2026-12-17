using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Enums;
using VideoRetentionPro.Domain.DTOs;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace VideoRetentionPro.Infrastructure.Hikvision.Parsing;

/// <summary>
/// Clase dedicada al parseo de respuestas XML y construcción de peticiones XML para la API de Hikvision.
/// Desacopla la lógica técnica del XML del servicio de comunicación API.
/// </summary>
public class HikvisionXmlParser
{
    private static readonly XNamespace HikvisionNamespace = "http://www.hikvision.com/ver20/XMLSchema";
    private readonly ILogger<HikvisionXmlParser> _logger;

    public HikvisionXmlParser(ILogger<HikvisionXmlParser> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public List<int> ParseMainVideoTracks(string xmlContent, string endpoint)
    {
        try
        {
            var document = XDocument.Parse(xmlContent);
            var tracks = new List<int>();

            if (endpoint.Contains("record/tracks"))
            {
                var trackElements = document.Descendants()
                    .Where(element => element.Name.LocalName == "Track");

                foreach (var track in trackElements)
                {
                    var idElement = track.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                    if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int trackId))
                    {
                        if (trackId < 100) trackId = trackId * 100 + 1;
                        if (trackId % 100 == 1) tracks.Add(trackId);
                    }
                }
            }
            else if (endpoint.Contains("Streaming/channels"))
            {
                var streamingChannels = document.Descendants()
                    .Where(element => element.Name.LocalName == "StreamingChannel");

                foreach (var channel in streamingChannels)
                {
                    var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                    var enabledElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "enabled");

                    if (idElement?.Value != null &&
                        int.TryParse(idElement.Value.Trim(), out int trackId) &&
                        string.Equals(enabledElement?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                    {
                        if (trackId % 100 == 1) tracks.Add(trackId);
                    }
                }
            }
            else if (endpoint.Contains("Video/inputs/channels"))
            {
                var videoChannels = document.Descendants()
                    .Where(element => element.Name.LocalName == "VideoInputChannel");

                foreach (var channel in videoChannels)
                {
                    var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                    var enabledElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "enabled");
                    var resDescElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "resDesc");

                    if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int channelId))
                    {
                        bool isEnabled = enabledElement == null || 
                                       string.Equals(enabledElement?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

                        bool hasVideo = HasValidAnalogVideoSignal(resDescElement?.Value);

                        if (isEnabled && hasVideo)
                        {
                            tracks.Add(channelId * 100 + 1);
                        }
                    }
                }
            }
            else if (endpoint.Contains("InputProxy/channels"))
            {
                var proxyChannels = document.Descendants()
                    .Where(element => element.Name.LocalName == "InputProxyChannel" || 
                                    element.Name.LocalName == "InputProxy");

                foreach (var channel in proxyChannels)
                {
                    var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                    if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int channelId))
                    {
                        tracks.Add(channelId * 100 + 1);
                    }
                }
            }

            return tracks.Distinct().OrderBy(t => t).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando tracks desde XML");
            return new List<int>();
        }
    }

    public Dictionary<int, bool> ParseDisabledVideoChannels(string xmlContent)
    {
        var disabledChannels = new Dictionary<int, bool>();
        try
        {
            var document = XDocument.Parse(xmlContent);
            var videoChannels = document.Descendants()
                .Where(element => element.Name.LocalName == "VideoInputChannel");

            foreach (var channel in videoChannels)
            {
                var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                var resDescElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "resDesc");

                if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int channelId))
                {
                    disabledChannels[channelId] = !HasValidAnalogVideoSignal(resDescElement?.Value);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando canales sin video");
        }
        return disabledChannels;
    }

    /// <summary>
    /// Determina si el descriptor de resolución (<resDesc>) de un canal analógico indica señal de video activa real.
    /// Muchos DVRs Hikvision omiten la etiqueta <resDesc> o la dejan vacía cuando el puerto BNC pierde señal,
    /// mientras que otros reportan explícitamente "NO VIDEO" / "NOVIDEO".
    /// </summary>
    public static bool HasValidAnalogVideoSignal(string? resDescValue)
    {
        if (string.IsNullOrWhiteSpace(resDescValue))
            return false;

        var normalized = resDescValue.Replace(" ", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (normalized.Length == 0)
            return false;

        return !normalized.Equals("NOVIDEO", StringComparison.OrdinalIgnoreCase) &&
               !normalized.Equals("NONE", StringComparison.OrdinalIgnoreCase) &&
               !normalized.Equals("OFFLINE", StringComparison.OrdinalIgnoreCase) &&
               !normalized.Equals("0*0", StringComparison.OrdinalIgnoreCase) &&
               !normalized.Equals("0x0", StringComparison.OrdinalIgnoreCase);
    }

    public Dictionary<int, string> ParseChannelNames(string xmlContent)
    {
        var channelNames = new Dictionary<int, string>();
        try
        {
            var document = XDocument.Parse(xmlContent);

            // Intentar parsear como VideoInputChannel
            var videoChannels = document.Descendants().Where(e => e.Name.LocalName == "VideoInputChannel");
            foreach (var channel in videoChannels) ExtractChannelNameFromElement(channel, channelNames);
            if (channelNames.Any()) return channelNames;

            // Intentar parsear como InputProxyChannel
            var proxyChannels = document.Descendants().Where(e => e.Name.LocalName == "InputProxyChannel" || e.Name.LocalName == "InputProxy");
            foreach (var channel in proxyChannels) ExtractChannelNameFromElement(channel, channelNames);
            if (channelNames.Any()) return channelNames;

            // Intentar parsear como StreamingChannel
            var streamingChannels = document.Descendants().Where(e => e.Name.LocalName == "StreamingChannel");
            foreach (var channel in streamingChannels)
            {
                var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
                var nameElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "channelName" || e.Name.LocalName == "name");

                if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int trackId))
                {
                    int channelId = trackId / 100;
                    if (channelId > 0 && trackId % 100 == 1)
                    {
                        var channelName = nameElement?.Value?.Trim();
                        if (!string.IsNullOrWhiteSpace(channelName) && !IsDefaultChannelName(channelName, channelId))
                        {
                            channelNames[channelId] = channelName;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando nombres de canales");
        }
        return channelNames;
    }

    public List<NvrUser> ParseUsers(string xmlContent)
    {
        var users = new List<NvrUser>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var userElements = doc.Descendants().Where(e => e.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase));

            foreach (var element in userElements)
            {
                var user = ParseUserElement(element);
                // Algunos DVRs devuelven las 16/32 ranuras fijas con <userName></userName> vacío en las libres
                if (user != null && !string.IsNullOrWhiteSpace(user.UserName))
                {
                    users.Add(user);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando lista de usuarios");
        }
        return users;
    }

    public NvrUser? ParseSingleUser(string xmlContent)
    {
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var userElement = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase))
                              ?? (doc.Root?.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase) == true ? doc.Root : null);

            if (userElement != null)
            {
                return ParseUserElement(userElement);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando detalle de usuario individual");
        }
        return null;
    }

    private NvrUser ParseUserElement(XElement element)
    {
        var user = new NvrUser
        {
            Id = GetElementValue(element, "id"),
            UserName = GetElementValue(element, "userName"),
            UserLevel = GetElementValue(element, "userLevel"),
            Priority = GetElementValue(element, "priority")
        };

        var remotePerm = element.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("remotePermissionList", StringComparison.OrdinalIgnoreCase));
        if (remotePerm != null)
        {
            var playbackVal = GetElementValue(remotePerm, "playback");
            if (bool.TryParse(playbackVal, out var pb)) user.AllowPlayback = pb;

            var previewVal = GetElementValue(remotePerm, "preview");
            if (bool.TryParse(previewVal, out var pv)) user.AllowLive = pv;

            var logVal = GetElementValue(remotePerm, "logSearch");
            if (bool.TryParse(logVal, out var ls)) user.AllowLogSearch = ls;

            var channelPerms = remotePerm.Descendants().Where(e => e.Name.LocalName.Equals("channelPermission", StringComparison.OrdinalIgnoreCase)).ToList();
            if (channelPerms.Count > 0)
            {
                var chList = new List<int>();
                foreach (var cp in channelPerms)
                {
                    var chId = GetElementValue(cp, "id");
                    var chPreview = GetElementValue(cp, "preview");
                    var chPlayback = GetElementValue(cp, "playback");
                    bool canLive = chPreview.Equals("true", StringComparison.OrdinalIgnoreCase);
                    bool canPlay = chPlayback.Equals("true", StringComparison.OrdinalIgnoreCase);
                    if ((canLive || canPlay) && int.TryParse(chId, out var idNum))
                    {
                        chList.Add(idNum);
                    }
                }
                if (chList.Count > 0)
                {
                    user.AllowedChannels = string.Join(",", chList.OrderBy(x => x));
                }
            }
        }

        if (string.Equals(user.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase))
        {
            user.AllowedChannels = "*";
            user.AllowLive = true;
            user.AllowPlayback = true;
        }

        return user;
    }

    public List<NvrSession> ParseSessions(string xmlContent)
    {
        var sessions = new List<NvrSession>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var sessionElements = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("Session", StringComparison.OrdinalIgnoreCase) || 
                            e.Name.LocalName.Equals("OnlineUser", StringComparison.OrdinalIgnoreCase));

            foreach (var element in sessionElements)
            {
                var rawIp = GetFirstElementValue(element, "ipAddress", "clientAddress");
                var cleanIp = rawIp.Replace("::ffff:", "").Replace("::", "").Trim();

                var session = new NvrSession
                {
                    Id = GetElementValue(element, "id"),
                    UserName = GetFirstElementValue(element, "userName", "clientName", "authUserName", "name", "userId"),
                    IpAddress = cleanIp,
                    UserLevel = GetElementValue(element, "userLevel")
                };

                var timeStr = GetElementValue(element, "loginTime");
                if (!string.IsNullOrWhiteSpace(timeStr))
                {
                    var cleanLoginStr = timeStr.Trim();
                    if (cleanLoginStr.Length >= 19 &&
                        cleanLoginStr[10] == 'T' &&
                        cleanLoginStr.EndsWith("Z", StringComparison.OrdinalIgnoreCase) &&
                        DateTime.TryParseExact(cleanLoginStr[..19], "yyyy-MM-ddTHH:mm:ss",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeLocal, out var wallLocal))
                    {
                        session.LoginTime = wallLocal;
                    }
                    else if (DateTime.TryParse(cleanLoginStr, out var loginTime))
                    {
                        session.LoginTime = loginTime;
                    }
                }
                sessions.Add(session);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando lista de sesiones");
        }
        return sessions;
    }

    /// <summary>
    /// Determina si un documento XML representa una respuesta válida de lista de sesiones
    /// (incluso si la lista está vacía porque ningún operador está conectado en ese momento).
    /// </summary>
    public bool IsSessionListResponse(string xmlContent)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
            return false;

        try
        {
            var doc = XDocument.Parse(xmlContent);
            var root = doc.Root?.Name.LocalName ?? string.Empty;

            if (root.Equals("sessionInformationList", StringComparison.OrdinalIgnoreCase) ||
                root.Equals("OnlineUserList", StringComparison.OrdinalIgnoreCase) ||
                root.Equals("userList", StringComparison.OrdinalIgnoreCase) ||
                root.Equals("SessionList", StringComparison.OrdinalIgnoreCase) ||
                root.Equals("sessionList", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return doc.Descendants().Any(e =>
                e.Name.LocalName.Equals("Session", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.Equals("OnlineUser", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parsea el estado de los discos duros desde la respuesta de
    /// /ISAPI/ContentMgmt/Storage/hdd o /ISAPI/ContentMgmt/Storage.
    /// </summary>
    public List<HddInfo> ParseHddStatus(string xmlContent)
    {
        var disks = new List<HddInfo>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var hddElements = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("hdd", StringComparison.OrdinalIgnoreCase));

            foreach (var element in hddElements)
            {
                var hdd = new HddInfo
                {
                    Id = GetElementValue(element, "id"),
                    Name = GetFirstElementValue(element, "hddName", "name"),
                    HddType = GetElementValue(element, "hddType"),
                    Status = GetElementValue(element, "status"),
                    Property = GetElementValue(element, "property"),
                    // Muchos firmwares incluyen serie/modelo directamente en la lista de discos;
                    // si no, se completan luego desde el endpoint SMART.
                    SerialNumber = GetFirstElementValue(element, "serialNumber", "serialNum", "hddSerialNumber", "sn"),
                    Model = GetFirstElementValue(element, "modelName", "model", "hddModelName", "hddModel")
                };

                if (long.TryParse(GetElementValue(element, "capacity"), out var capacity))
                    hdd.CapacityMb = capacity;
                if (long.TryParse(GetFirstElementValue(element, "freeSpace", "usableSpace"), out var freeSpace))
                    hdd.FreeSpaceMb = freeSpace;

                // Días de uso: horas de encendido (SMART). Puede venir como hijo directo
                // o anidado en un bloque SMART; el nombre varía según firmware.
                var powerOnRaw = element.Descendants()
                    .FirstOrDefault(d =>
                        d.Name.LocalName.Equals("powerOnTime", StringComparison.OrdinalIgnoreCase) ||
                        d.Name.LocalName.Equals("hddPowerOnTime", StringComparison.OrdinalIgnoreCase) ||
                        d.Name.LocalName.Equals("powerOnHours", StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim();
                if (int.TryParse(powerOnRaw, out var powerOnHours) && powerOnHours >= 0)
                    hdd.PowerOnHours = powerOnHours;

                disks.Add(hdd);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando estado de discos duros");
        }
        return disks;
    }

    /// <summary>
    /// Extrae las horas de encendido (SMART Power_On_Hours) desde la respuesta del endpoint
    /// SMART de un disco (/ISAPI/ContentMgmt/Storage/hdd/{id}/smart). Estas horas NO suelen
    /// venir en la lista básica de discos, por eso "Días de uso" salía siempre N/D.
    /// Tolera dos formatos: un elemento directo (powerOnTime/powerOnHours) o el atributo
    /// SMART id=9 "Power_On_Hours" cuyo rawValue contiene las horas.
    /// </summary>
    public int? ParseSmartPowerOnHours(string xmlContent) => ParseSmartDiskDetails(xmlContent).powerOnHours;

    /// <summary>
    /// Extrae del XML SMART de un disco las horas de encendido, el número de serie y el modelo.
    /// Tolera variaciones de firmware (elemento directo o atributo SMART id=9).
    /// </summary>
    public (int? powerOnHours, string serial, string model) ParseSmartDiskDetails(string xmlContent)
    {
        int? powerOnHours = null;
        var serial = string.Empty;
        var model = string.Empty;

        try
        {
            var doc = XDocument.Parse(xmlContent);

            // Serie y modelo del disco (nombres varían según firmware y endpoint SMARTTest/status).
            serial = FindFirstDescendantValue(doc, "serialNum", "serialNumber", "hddSerialNumber", "diskSerial", "sn");
            model = FindFirstDescendantValue(doc, "modelName", "model", "hddModelName", "hddModel", "diskModel");

            // 1. Elemento directo con las horas de encendido (algunos firmwares lo exponen en horas o en días).
            var directRaw = doc.Descendants()
                .FirstOrDefault(d =>
                    d.Name.LocalName.Equals("powerOnTime", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.LocalName.Equals("powerOnHours", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.LocalName.Equals("hddPowerOnTime", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            if (TryExtractLeadingLong(directRaw, out var directHours) && directHours >= 0)
            {
                powerOnHours = (int)Math.Min(directHours, int.MaxValue);
                return (powerOnHours, serial, model);
            }

            var directDaysRaw = doc.Descendants()
                .FirstOrDefault(d =>
                    d.Name.LocalName.Equals("powerOnDays", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.LocalName.Equals("workDays", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.LocalName.Equals("lifeSpan", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            if (TryExtractLeadingLong(directDaysRaw, out var directDays) && directDays > 0)
            {
                powerOnHours = (int)Math.Min(directDays * 24L, int.MaxValue);
                return (powerOnHours, serial, model);
            }

            // 2. Atributo SMART Power_On_Hours (id 9): las horas están en <rawValue> (puede venir decimal o "12345 (0x3039)").
            var attributes = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("attribute", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("smartAttribute", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("SMARTAttribute", StringComparison.OrdinalIgnoreCase));

            foreach (var attr in attributes)
            {
                var id = GetFirstElementValue(attr, "id", "attributeID", "attrID").Trim();
                var normalizedName = GetFirstElementValue(attr, "name", "attributeName")
                    .Replace("_", "", StringComparison.OrdinalIgnoreCase)
                    .Replace(" ", "", StringComparison.OrdinalIgnoreCase);

                var isPowerOnHours = id == "9" || id == "09" ||
                    normalizedName.Contains("PowerOnHours", StringComparison.OrdinalIgnoreCase) ||
                    normalizedName.Contains("PowerOnTime", StringComparison.OrdinalIgnoreCase);
                if (!isPowerOnHours)
                    continue;

                var raw = GetFirstElementValue(attr, "rawValue", "raw", "value").Trim();
                if (TryExtractLeadingLong(raw, out var hours) && hours >= 0)
                {
                    powerOnHours = (int)Math.Min(hours, int.MaxValue);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo parsear el detalle SMART del disco");
        }
        return (powerOnHours, serial, model);
    }

    private static bool TryExtractLeadingLong(string? raw, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var clean = raw.Trim();
        if (long.TryParse(clean, out value))
            return true;

        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(clean[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        int len = 0;
        while (len < clean.Length && char.IsDigit(clean[len]))
            len++;

        return len > 0 && long.TryParse(clean[..len], out value);
    }

    /// <summary>
    /// Parsea la identidad del grabador desde /ISAPI/System/deviceInfo y normaliza deviceType
    /// cuando un DVR TurboHD reporta "IPC" de fábrica.
    /// </summary>
    public NvrDeviceInfo ParseDeviceInfo(string xmlContent)
    {
        var info = new NvrDeviceInfo();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            info.SerialNumber = FindFirstDescendantValue(doc, "serialNumber", "serialNo");
            info.Model = FindFirstDescendantValue(doc, "model", "deviceModel");
            info.FirmwareVersion = FindFirstDescendantValue(doc, "firmwareVersion");
            info.MacAddress = FindFirstDescendantValue(doc, "macAddress");
            info.DeviceName = FindFirstDescendantValue(doc, "deviceName");
            info.DeviceType = NormalizeRecorderDeviceType(
                FindFirstDescendantValue(doc, "deviceType"),
                info.Model);
            info.HardwareVersion = FindFirstDescendantValue(doc, "hardwareVersion");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando deviceInfo");
        }
        return info;
    }

    /// <summary>
    /// Normaliza el tipo de grabador cuando el firmware reporta "IPC" en modelos que son físicamente DVR o NVR.
    /// </summary>
    public static string NormalizeRecorderDeviceType(string? rawDeviceType, string? model)
    {
        var cleanType = (rawDeviceType ?? string.Empty).Trim();
        var cleanModel = (model ?? string.Empty).Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(cleanType) || cleanType.Equals("IPC", StringComparison.OrdinalIgnoreCase))
        {
            if (cleanModel.StartsWith("DS-71", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-72", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-73", StringComparison.Ordinal) ||
                cleanModel.StartsWith("IDS-72", StringComparison.Ordinal) ||
                cleanModel.StartsWith("IDS-73", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-80", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-81", StringComparison.Ordinal))
            {
                return "DVR";
            }

            if (cleanModel.StartsWith("DS-76", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-77", StringComparison.Ordinal) ||
                cleanModel.StartsWith("DS-96", StringComparison.Ordinal) ||
                cleanModel.StartsWith("IDS-76", StringComparison.Ordinal) ||
                cleanModel.StartsWith("IDS-77", StringComparison.Ordinal) ||
                cleanModel.StartsWith("IDS-96", StringComparison.Ordinal))
            {
                return "NVR";
            }
        }

        return cleanType;
    }

    /// <summary>
    /// Parsea la hora local del grabador desde /ISAPI/System/time (<localTime>) y la devuelve
    /// en el mismo marco temporal (DateTimeKind.Utc nominal sobre la hora de pared del equipo)
    /// que utiliza ISAPI/ContentMgmt/search.
    /// </summary>
    public DateTime? ParseDeviceTime(string xmlContent)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
            return null;

        try
        {
            var doc = XDocument.Parse(xmlContent);
            var rawTime = FindFirstDescendantValue(doc, "localTime", "currentDeviceTime");
            if (string.IsNullOrWhiteSpace(rawTime))
                return null;

            var clean = rawTime.Trim();
            // Extraer los primeros 19 caracteres yyyy-MM-ddTHH:mm:ss ignorando sufijo Z o zona (-05:00)
            // para preservar la hora de pared exacta del grabador.
            if (clean.Length >= 19 && clean[10] == 'T')
            {
                var wallClockPart = clean[..19];
                if (DateTime.TryParseExact(
                        wallClockPart,
                        "yyyy-MM-ddTHH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,
                        out var wallClock))
                {
                    return DateTime.SpecifyKind(wallClock, DateTimeKind.Utc);
                }
            }

            if (clean.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^1];

            if (DateTimeOffset.TryParse(clean, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dto))
            {
                return DateTime.SpecifyKind(dto.DateTime, DateTimeKind.Utc);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo parsear /ISAPI/System/time");
        }

        return null;
    }

    /// <summary>
    /// Parsea las cámaras IP conectadas desde /ISAPI/ContentMgmt/InputProxy/channels.
    /// Los campos de modelo/serie/firmware dependen de lo que exponga cada firmware.
    /// </summary>
    public List<CameraDescriptor> ParseInputProxyCameras(string xmlContent)
    {
        var cameras = new List<CameraDescriptor>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var channels = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("InputProxyChannel", StringComparison.OrdinalIgnoreCase));

            foreach (var channel in channels)
            {
                var idText = GetElementValue(channel, "id").Trim();
                if (!int.TryParse(idText, out var channelNumber))
                    continue;

                var descriptor = channel.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("sourceInputPortDescriptor", StringComparison.OrdinalIgnoreCase));

                var camera = new CameraDescriptor
                {
                    ChannelNumber = channelNumber,
                    CameraType = "IP",
                    Name = GetFirstElementValue(channel, "name", "channelName")
                };

                if (descriptor != null)
                {
                    camera.IpAddress = GetFirstElementValue(descriptor, "ipAddress", "ipv4Address", "address");
                    camera.Model = GetFirstElementValue(descriptor, "model", "deviceModel");
                    camera.SerialNumber = GetFirstElementValue(descriptor, "serialNumber", "serialNo");
                    camera.FirmwareVersion = GetFirstElementValue(descriptor, "firmwareVersion");
                }

                // Filtrar slots IP vacíos de fábrica (sin IP real asignada, sin modelo, sin serie y sin nombre personalizado)
                bool hasIp = !string.IsNullOrWhiteSpace(camera.IpAddress) && camera.IpAddress != "0.0.0.0";
                bool hasHardwareInfo = !string.IsNullOrWhiteSpace(camera.SerialNumber) || !string.IsNullOrWhiteSpace(camera.Model);
                bool hasCustomName = !IsDefaultChannelName(camera.Name, channelNumber);

                if (!hasIp && !hasHardwareInfo && !hasCustomName)
                {
                    continue; // Es un slot virtual vacío del NVR, no una cámara real
                }

                cameras.Add(camera);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando cámaras IP (InputProxy)");
        }
        return cameras;
    }

    /// <summary>
    /// Parsea el estado en línea de las cámaras IP desde
    /// /ISAPI/ContentMgmt/InputProxy/channels/status. Devuelve canal -> en línea.
    /// </summary>
    public Dictionary<int, bool> ParseInputProxyChannelStatus(string xmlContent)
    {
        var status = new Dictionary<int, bool>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var items = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("InputProxyChannelStatus", StringComparison.OrdinalIgnoreCase));

            foreach (var item in items)
            {
                // id: primer descendiente "id" (tolera anidamiento).
                var idText = item.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("id", StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim();
                if (!int.TryParse(idText, out var channel))
                    continue;

                // Estado en línea: buscamos el campo en cualquier nivel del item.
                var onlineElement = item.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName.Equals("online", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.LocalName.Equals("onlineStatus", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.LocalName.Equals("connectionStatus", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.LocalName.Equals("onlineState", StringComparison.OrdinalIgnoreCase));

                if (onlineElement == null)
                    continue; // Sin dato claro: NO asumimos offline (se deja el valor por defecto).

                var text = (onlineElement.Value ?? "").Trim().ToLowerInvariant();
                bool offline = text is "false" or "offline" or "0" or "no" or "off"
                    or "disconnect" or "disconnected" or "notconnect" or "notconnected";
                status[channel] = !offline;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo parsear el estado de canales IP");
        }
        return status;
    }

    private string FindFirstDescendantValue(XDocument doc, params string[] localNames)
    {
        foreach (var name in localNames)
        {
            var value = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return string.Empty;
    }

    public (bool success, DateTime? firstClip) ParseSearchResponse(string xmlContent)
    {
        try
        {
            var document = XDocument.Parse(xmlContent);
            var rootName = document.Root?.Name.LocalName ?? string.Empty;

            // Algunos firmwares devuelven HTTP 200 con <ResponseStatus> de error cuando el índice falla
            if (rootName.Equals("ResponseStatus", StringComparison.OrdinalIgnoreCase))
            {
                return (false, null);
            }

            var statusStrg = document.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("responseStatusStrg", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();

            if (!string.IsNullOrWhiteSpace(statusStrg) &&
                (statusStrg.Equals("ERROR", StringComparison.OrdinalIgnoreCase) ||
                 statusStrg.Equals(" ABNORMAL", StringComparison.OrdinalIgnoreCase) ||
                 statusStrg.Equals("ABNORMAL", StringComparison.OrdinalIgnoreCase)))
            {
                return (false, null);
            }

            // DEV-01: buscar por LocalName para tolerar firmwares legacy que usan
            // un namespace distinto (ej. ver10/XMLSchema) o sin namespace.
            var firstMatchItem = document.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "searchMatchItem");
            var startTimeElement = firstMatchItem?.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "startTime");

            if (startTimeElement?.Value == null) return (true, null);

            var timeString = startTimeElement.Value.Trim();
            if (timeString.EndsWith("Z", StringComparison.OrdinalIgnoreCase)) timeString = timeString[..^1];

            if (TryParseDateTime(timeString, out DateTime parsedDate))
            {
                var utcDate = DateTime.SpecifyKind(parsedDate, DateTimeKind.Utc);
                if (RetentionValidation.IsValidRecordingDate(utcDate)) return (true, utcDate);
                _logger.LogWarning("Fecha inválida detectada: {date}", utcDate);
                return (true, DateTime.MinValue);
            }
            return (true, DateTime.MinValue);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando respuesta de búsqueda");
            return (false, null);
        }
    }

    public string BuildSearchRequestXml(int trackId, DateTime startUtc, DateTime endUtc, bool includeMetadata, bool useAlternativeTrackFormat)
    {
        var startTimeString = startUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var endTimeString = endUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var searchId = Guid.NewGuid().ToString("B");

        var rootElement = new XElement(HikvisionNamespace + "CMSearchDescription",
            new XAttribute("version", "1.0"),
            new XElement(HikvisionNamespace + "searchID", searchId),
            CreateTrackElement(trackId, useAlternativeTrackFormat),
            new XElement(HikvisionNamespace + "timeSpanList",
                new XElement(HikvisionNamespace + "timeSpan",
                    new XElement(HikvisionNamespace + "startTime", startTimeString),
                    new XElement(HikvisionNamespace + "endTime", endTimeString)
                )
            ),
            includeMetadata ? CreateMetadataElement() : null,
            new XElement(HikvisionNamespace + "searchResultPosition", 0),
            new XElement(HikvisionNamespace + "maxResults", 1)
        );

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), rootElement).ToString(SaveOptions.DisableFormatting);
    }

    private XElement CreateTrackElement(int trackId, bool useAlternativeFormat)
    {
        var elementName = useAlternativeFormat ? "trackList" : "trackIDList";
        return new XElement(HikvisionNamespace + elementName, new XElement(HikvisionNamespace + "trackID", trackId));
    }

    private XElement CreateMetadataElement()
    {
        return new XElement(HikvisionNamespace + "metadataList", new XElement(HikvisionNamespace + "metadataDescriptor", "recordType.meta.hikvision.com/timing"));
    }

    private void ExtractChannelNameFromElement(XElement channel, Dictionary<int, string> channelNames)
    {
        try
        {
            var idElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "id");
            var nameElement = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "name" || e.Name.LocalName == "channelName" || e.Name.LocalName == "alias");

            if (idElement?.Value != null && int.TryParse(idElement.Value.Trim(), out int channelId))
            {
                var channelName = nameElement?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(channelName) && !IsDefaultChannelName(channelName, channelId))
                {
                    channelNames[channelId] = channelName;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error extrayendo nombre de canal");
        }
    }

    /// <summary>
    /// Determina si un nombre de canal es el nombre genérico asignado de fábrica por el grabador.
    /// Si devuelve true, indica que nadie le ha asignado un nombre descriptivo en sitio (ej. "Camera 01").
    /// </summary>
    public static bool IsDefaultChannelName(string? name, int channelId)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var clean = name.Trim();
        return clean.Equals($"Camera {channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Camera {channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Camera{channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Camera{channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Canal {channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Canal {channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Canal{channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Canal{channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Channel {channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Channel {channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Channel{channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"Channel{channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IPCamera {channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IPCamera {channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IPCamera{channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IPCamera{channelId}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IP Camera {channelId:D2}", StringComparison.OrdinalIgnoreCase) ||
               clean.Equals($"IP Camera {channelId}", StringComparison.OrdinalIgnoreCase);
    }

    private string GetElementValue(XElement parent, string localName) => parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    private string GetFirstElementValue(XElement parent, params string[] localNames)
    {
        foreach (var name in localNames)
        {
            var val = GetElementValue(parent, name);
            if (!string.IsNullOrWhiteSpace(val)) return val;

            // Búsqueda recursiva en descendientes (para elementos anidados como <params><userName>...)
            var desc = parent.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
        }
        return "";
    }

    private bool TryParseDateTime(string dateString, out DateTime result)
    {
        if (DateTime.TryParseExact(
                dateString,
                "yyyy-MM-ddTHH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out result))
        {
            return true;
        }

        if (DateTimeOffset.TryParse(
                dateString,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var dto))
        {
            result = dto.DateTime;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Construye el XML de creación de usuario para ISAPI/Security/users con rol y permisos opcionales por cámara.
    /// </summary>
    public string BuildCreateUserXml(CreateNvrUserRequest request, int newUserId = 2)
    {
        var remotePermission = new XElement(HikvisionNamespace + "remotePermissionList",
            new XElement(HikvisionNamespace + "playback", request.AllowPlayback.ToString().ToLowerInvariant()),
            new XElement(HikvisionNamespace + "preview", request.AllowLive.ToString().ToLowerInvariant()),
            new XElement(HikvisionNamespace + "logSearch", request.AllowLogSearch.ToString().ToLowerInvariant())
        );

        // Si no es Administrador y tiene canales configurados, añadimos la lista granular de permisos por canal
        if (!string.Equals(request.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase) && 
            request.ChannelPermissions != null && request.ChannelPermissions.Count > 0)
        {
            var channelPermList = new XElement(HikvisionNamespace + "channelPermissionList");
            foreach (var ch in request.ChannelPermissions)
            {
                if (ch.AllowLive || ch.AllowPlayback)
                {
                    channelPermList.Add(new XElement(HikvisionNamespace + "channelPermission",
                        new XElement(HikvisionNamespace + "id", ch.ChannelNumber),
                        new XElement(HikvisionNamespace + "preview", ch.AllowLive.ToString().ToLowerInvariant()),
                        new XElement(HikvisionNamespace + "playback", ch.AllowPlayback.ToString().ToLowerInvariant())
                    ));
                }
            }
            if (channelPermList.HasElements)
            {
                remotePermission.Add(channelPermList);
            }
        }

        var root = new XElement(HikvisionNamespace + "User",
            new XAttribute("version", "2.0"),
            new XElement(HikvisionNamespace + "id", newUserId),
            new XElement(HikvisionNamespace + "userName", request.UserName),
            new XElement(HikvisionNamespace + "password", request.Password),
            new XElement(HikvisionNamespace + "userLevel", request.UserLevel),
            new XElement(HikvisionNamespace + "priority", request.Priority ?? "normal"),
            new XElement(HikvisionNamespace + "userType", "remote"),
            remotePermission
        );

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Valida el nombre de usuario y la contraseña conforme a las reglas de hardware y firmware
    /// de los grabadores Hikvision (V3.3 a V4.84: longitud 8-32, combinación de tipos de caracteres,
    /// prohibición de incluir el nombre de usuario en la contraseña y caracteres válidos).
    /// </summary>
    public static (bool isValid, string errorMessage) ValidateUserCredentialsForDevice(string? userName, string? password)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return (false, "Debe especificar un nombre de usuario.");
        }

        var cleanUser = userName.Trim();
        if (cleanUser.Length > 32)
        {
            return (false, "El nombre de usuario no puede exceder los 32 caracteres en grabadores Hikvision.");
        }

        if (string.Equals(cleanUser, "admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanUser, "administrator", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanUser, "root", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanUser, "default", StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"El nombre de usuario '{cleanUser}' está reservado por el sistema del grabador.");
        }

        foreach (char c in cleanUser)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-'))
            {
                return (false, "El nombre de usuario solo puede contener letras (sin tildes ni espacios), números, guion bajo (_) o guion medio (-).");
            }
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            return (false, "La contraseña no puede estar vacía.");
        }

        if (password.Length < 8 || password.Length > 32)
        {
            return (false, "La contraseña debe tener entre 8 y 32 caracteres (los firmwares Hikvision V4.x rechazan claves menores a 8 caracteres).");
        }

        // Regla anti-espejo nativa de Hikvision (isSupportWeakPassword = false):
        // La contraseña no puede contener el nombre de usuario ni el nombre de usuario al revés
        if (cleanUser.Length >= 3)
        {
            var reversedUser = new string(cleanUser.Reverse().ToArray());
            if (password.Contains(cleanUser, StringComparison.OrdinalIgnoreCase) ||
                password.Contains(reversedUser, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Por política de seguridad del firmware Hikvision, la contraseña no puede contener el nombre de usuario (ni al revés).");
            }
        }

        int categories = 0;
        if (password.Any(char.IsUpper)) categories++;
        if (password.Any(char.IsLower)) categories++;
        if (password.Any(char.IsDigit)) categories++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) categories++;

        if (categories < 2)
        {
            return (false, "La contraseña es demasiado simple para el grabador. Debe combinar al menos 2 tipos de caracteres (letras mayúsculas, minúsculas, números o símbolos).");
        }

        return (true, string.Empty);
    }

    /// <summary>
    /// Extrae el namespace XML raíz reportado por el grabador (ej. ver20, ver10 o std-cgi)
    /// para mantener compatibilidad con DVRs heredados (V3.3.2 / V3.4.x).
    /// </summary>
    public static string ExtractXmlNamespace(string? xmlContent)
    {
        if (!string.IsNullOrWhiteSpace(xmlContent))
        {
            try
            {
                var doc = XDocument.Parse(xmlContent);
                var ns = doc.Root?.Name.NamespaceName;
                if (!string.IsNullOrWhiteSpace(ns))
                {
                    return ns;
                }
            }
            catch
            {
                // Usar namespace por defecto
            }
        }
        return HikvisionNamespace.NamespaceName;
    }

    /// <summary>
    /// Construye el XML estándar ISAPI (<User version="1.0">) requerido por grabadores Hikvision NVR/DVR
    /// para crear o actualizar una cuenta en /ISAPI/Security/users/{id}, adaptándose al namespace del equipo.
    /// </summary>
    public string BuildStandardUserXml(
        CreateNvrUserRequest request,
        int userId,
        string? adminPassword = null,
        string? overrideUserLevel = null,
        bool includeBondAddresses = false,
        string? xmlNamespace = null)
    {
        XNamespace ns = !string.IsNullOrWhiteSpace(xmlNamespace) ? XNamespace.Get(xmlNamespace) : HikvisionNamespace;

        var level = !string.IsNullOrWhiteSpace(overrideUserLevel)
            ? overrideUserLevel
            : (string.IsNullOrWhiteSpace(request.UserLevel) ? "Operator" : request.UserLevel);

        var root = new XElement(ns + "User",
            new XAttribute("version", "1.0"),
            new XElement(ns + "id", userId),
            new XElement(ns + "userName", request.UserName.Trim()),
            new XElement(ns + "password", request.Password)
        );

        if (includeBondAddresses)
        {
            root.Add(
                new XElement(ns + "bondIpAddressList",
                    new XElement(ns + "bondIpAddress",
                        new XElement(ns + "id", 1),
                        new XElement(ns + "ipAddress", "0.0.0.0"),
                        new XElement(ns + "ipv6Address", "::")
                    )
                ),
                new XElement(ns + "bondMacAddressList",
                    new XElement(ns + "bondMacAddress",
                        new XElement(ns + "id", 1),
                        new XElement(ns + "macAddress", "00:00:00:00:00:00")
                    )
                )
            );
        }

        root.Add(new XElement(ns + "userLevel", level));

        if (!string.IsNullOrWhiteSpace(adminPassword))
        {
            root.Add(new XElement(ns + "loginPassword", adminPassword));
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Clona el nodo <User> nativo devuelto por GET /ISAPI/Security/users/{id} en un DVR/NVR (muchos DVRs
    /// TurboHD V3.4-V4.21 pre-alojan las 16/32 ranuras y exigen conservar sus nodos nativos exactos al hacer PUT).
    /// </summary>
    public string? BuildClonedUserFromTemplateXml(
        string? templateXml,
        CreateNvrUserRequest request,
        int userId,
        string? adminPassword,
        bool lowercaseUserLevel)
    {
        if (string.IsNullOrWhiteSpace(templateXml))
            return null;

        try
        {
            var doc = XDocument.Parse(templateXml);
            var userNode = doc.Root?.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase) == true
                ? new XElement(doc.Root)
                : doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase)) is XElement found
                    ? new XElement(found)
                    : null;

            if (userNode == null)
                return null;

            var ns = userNode.Name.Namespace;
            string effectiveLevel = MapDeviceUserLevel(request.UserLevel, lowercaseUserLevel);

            SetOrCreateChildElement(userNode, ns, "id", userId.ToString(), afterLocalName: null);
            SetOrCreateChildElement(userNode, ns, "userName", request.UserName.Trim(), afterLocalName: "id");
            SetOrCreateChildElement(userNode, ns, "password", request.Password, afterLocalName: "userName");

            if (userNode.Elements().Any(e => e.Name.LocalName.Equals("userLevel", StringComparison.OrdinalIgnoreCase)))
            {
                SetElementValueIfPresent(userNode, "userLevel", effectiveLevel);
            }
            else
            {
                userNode.Add(new XElement(ns + "userLevel", effectiveLevel));
            }

            if (!string.IsNullOrWhiteSpace(adminPassword))
            {
                SetOrCreateChildElement(userNode, ns, "loginPassword", adminPassword, afterLocalName: "userLevel");
            }
            else
            {
                userNode.Elements()
                    .Where(e => e.Name.LocalName.Equals("loginPassword", StringComparison.OrdinalIgnoreCase))
                    .Remove();
            }

            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + userNode.ToString(SaveOptions.DisableFormatting);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No se pudo clonar plantilla nativa de <User> para ID {UserId}", userId);
            return null;
        }
    }

    public static string MapDeviceUserLevel(string? requestedLevel, bool lowercase)
    {
        var raw = string.IsNullOrWhiteSpace(requestedLevel) ? "Operator" : requestedLevel.Trim();
        if (raw.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || raw.Equals("admin", StringComparison.OrdinalIgnoreCase))
            return lowercase ? "administrator" : "Administrator";
        if (raw.Equals("User", StringComparison.OrdinalIgnoreCase) || raw.Equals("Viewer", StringComparison.OrdinalIgnoreCase))
            return lowercase ? "viewer" : "Viewer";
        return lowercase ? "operator" : "Operator";
    }

    private static void SetOrCreateChildElement(XElement parent, XNamespace ns, string localName, string value, string? afterLocalName)
    {
        var existing = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Value = value;
            return;
        }

        var newElem = new XElement(ns + localName, value);
        if (!string.IsNullOrWhiteSpace(afterLocalName))
        {
            var anchor = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(afterLocalName, StringComparison.OrdinalIgnoreCase));
            if (anchor != null)
            {
                anchor.AddAfterSelf(newElem);
                return;
            }
        }

        parent.Add(newElem);
    }

    /// <summary>
    /// Construye las variantes XML de permisos (<UserPermission> individual y <UserPermissionList> acotada)
    /// para aplicar permisos de cámara en /ISAPI/Security/userPermission/{id} o /ISAPI/Security/userPermission.
    /// Si se provee el XML actual del grabador, modifica la plantilla nativa del equipo preservando su namespace
    /// original (ver10/ver20) y todas sus etiquetas específicas de firmware.
    /// </summary>
    public (string singleUserPermissionXml, string singleEntryListXml, string compactStandaloneXml) BuildUserPermissionPayloads(
        string? existingPermissionsXml,
        int userId,
        CreateNvrUserRequest request)
    {
        string userType = MapRoleToUserType(request.UserLevel);
        string detectedNs = ExtractXmlNamespace(existingPermissionsXml);
        XNamespace ns = XNamespace.Get(detectedNs);
        string compactStandalone = BuildCompactUserPermissionXml(userId, userType, request, ns);

        if (!string.IsNullOrWhiteSpace(existingPermissionsXml))
        {
            try
            {
                var doc = XDocument.Parse(existingPermissionsXml);
                var rootNs = doc.Root?.Name.Namespace ?? ns;
                var rootVersion = doc.Root?.Attribute("version")?.Value ?? "1.0";

                var targetNode = doc.Descendants()
                    .FirstOrDefault(e =>
                        e.Name.LocalName.Equals("UserPermission", StringComparison.OrdinalIgnoreCase) &&
                        (GetFirstElementValue(e, "userID", "id") == userId.ToString()));

                if (targetNode != null)
                {
                    var clonedNode = new XElement(targetNode);
                    ApplyPermissionsToNode(clonedNode, userId, userType, request);

                    var singleXml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                                    clonedNode.ToString(SaveOptions.DisableFormatting);

                    var listRoot = new XElement(rootNs + "UserPermissionList",
                        new XAttribute("version", rootVersion),
                        new XElement(clonedNode));

                    var listXml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                                  listRoot.ToString(SaveOptions.DisableFormatting);

                    return (singleXml, listXml, compactStandalone);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No se pudo reutilizar plantilla nativa de UserPermission; se usará esquema estándar.");
            }
        }

        var fallbackList = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            new XElement(ns + "UserPermissionList",
                new XAttribute("version", "1.0"),
                XDocument.Parse(compactStandalone).Root!
            ).ToString(SaveOptions.DisableFormatting);

        return (compactStandalone, fallbackList, compactStandalone);
    }

    private static string MapRoleToUserType(string? userLevel)
    {
        if (string.Equals(userLevel, "Administrator", StringComparison.OrdinalIgnoreCase))
            return "admin";
        if (string.Equals(userLevel, "User", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(userLevel, "Viewer", StringComparison.OrdinalIgnoreCase))
            return "viewer";
        return "operator";
    }

    private static void ApplyPermissionsToNode(XElement userPermNode, int userId, string userType, CreateNvrUserRequest request)
    {
        SetElementValueIfPresent(userPermNode, "id", userId.ToString());
        SetElementValueIfPresent(userPermNode, "userID", userId.ToString());
        SetElementValueIfPresent(userPermNode, "userType", userType);

        var channelMap = request.ChannelPermissions?
            .GroupBy(c => c.ChannelNumber)
            .ToDictionary(g => g.Key, g => g.First());

        bool hasChannelFilter = channelMap != null && channelMap.Count > 0 &&
                                !string.Equals(request.UserLevel, "Administrator", StringComparison.OrdinalIgnoreCase);

        var permissionSections = userPermNode.Elements()
            .Where(e => e.Name.LocalName.Equals("remotePermission", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("localPermission", StringComparison.OrdinalIgnoreCase));

        foreach (var section in permissionSections)
        {
            SetElementValueIfPresent(section, "preview", request.AllowLive ? "true" : "false");
            SetElementValueIfPresent(section, "playBack", request.AllowPlayback ? "true" : "false");
            SetElementValueIfPresent(section, "playback", request.AllowPlayback ? "true" : "false");
            SetElementValueIfPresent(section, "logOrStateCheck", request.AllowLogSearch ? "true" : "false");
            SetElementValueIfPresent(section, "record", request.AllowPlayback ? "true" : "false");
            SetElementValueIfPresent(section, "backup", request.AllowPlayback ? "true" : "false");

            var videoChElements = section.Descendants()
                .Where(e => e.Name.LocalName.Equals("videoChannelPermission", StringComparison.OrdinalIgnoreCase));

            foreach (var vch in videoChElements)
            {
                var idStr = vch.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("id", StringComparison.OrdinalIgnoreCase))?.Value;
                if (!int.TryParse(idStr, out int chNum)) continue;

                bool chLive = request.AllowLive;
                bool chPlay = request.AllowPlayback;

                if (hasChannelFilter && channelMap != null)
                {
                    if (channelMap.TryGetValue(chNum, out var dto))
                    {
                        chLive = dto.AllowLive && request.AllowLive;
                        chPlay = dto.AllowPlayback && request.AllowPlayback;
                    }
                    else
                    {
                        chLive = false;
                        chPlay = false;
                    }
                }

                SetElementValueIfPresent(vch, "preview", chLive ? "true" : "false");
                SetElementValueIfPresent(vch, "playBack", chPlay ? "true" : "false");
                SetElementValueIfPresent(vch, "playback", chPlay ? "true" : "false");
                SetElementValueIfPresent(vch, "record", chPlay ? "true" : "false");
                SetElementValueIfPresent(vch, "backup", chPlay ? "true" : "false");
            }

            var ptzChElements = section.Descendants()
                .Where(e => e.Name.LocalName.Equals("ptzChannelPermission", StringComparison.OrdinalIgnoreCase));

            foreach (var pch in ptzChElements)
            {
                var idStr = pch.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("id", StringComparison.OrdinalIgnoreCase))?.Value;
                if (!int.TryParse(idStr, out int chNum)) continue;

                bool ptzAllowed = request.AllowLive;
                if (hasChannelFilter && channelMap != null)
                {
                    ptzAllowed = channelMap.TryGetValue(chNum, out var dto) && dto.AllowLive && request.AllowLive;
                }
                SetElementValueIfPresent(pch, "ptzControl", ptzAllowed ? "true" : "false");
            }
        }
    }

    private static string BuildCompactUserPermissionXml(int userId, string userType, CreateNvrUserRequest request, XNamespace ns)
    {
        var videoList = new XElement(ns + "videoChannelPermissionList");
        if (request.ChannelPermissions != null && request.ChannelPermissions.Count > 0)
        {
            foreach (var ch in request.ChannelPermissions.OrderBy(c => c.ChannelNumber))
            {
                bool chLive = ch.AllowLive && request.AllowLive;
                bool chPlay = ch.AllowPlayback && request.AllowPlayback;
                videoList.Add(new XElement(ns + "videoChannelPermission",
                    new XElement(ns + "id", ch.ChannelNumber),
                    new XElement(ns + "preview", chLive ? "true" : "false"),
                    new XElement(ns + "playBack", chPlay ? "true" : "false"),
                    new XElement(ns + "record", chPlay ? "true" : "false")
                ));
            }
        }

        var remotePerm = new XElement(ns + "remotePermission",
            new XAttribute("version", "1.0"),
            new XElement(ns + "playBack", request.AllowPlayback ? "true" : "false"),
            new XElement(ns + "preview", request.AllowLive ? "true" : "false"),
            new XElement(ns + "record", request.AllowPlayback ? "true" : "false")
        );

        if (videoList.HasElements)
        {
            remotePerm.Add(videoList);
        }

        remotePerm.Add(new XElement(ns + "logOrStateCheck", request.AllowLogSearch ? "true" : "false"));

        var root = new XElement(ns + "UserPermission",
            new XAttribute("version", "1.0"),
            new XElement(ns + "id", userId),
            new XElement(ns + "userID", userId),
            new XElement(ns + "userType", userType),
            remotePerm
        );

        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + root.ToString(SaveOptions.DisableFormatting);
    }

    private static void SetElementValueIfPresent(XElement parent, string localName, string value)
    {
        var elem = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
        if (elem != null)
        {
            elem.Value = value;
        }
    }

    /// <summary>
    /// Evalúa si una respuesta HTTP de Hikvision ISAPI fue realmente exitosa.
    /// Muchos grabadores devuelven HTTP 200 OK aún cuando la operación falló (con statusCode != 1 en ResponseStatus).
    /// </summary>
    public static bool IsIsapiResponseSuccess(System.Net.Http.HttpResponseMessage? response, string? responseContent)
    {
        if (response == null) return false;

        if (!string.IsNullOrWhiteSpace(responseContent) &&
            responseContent.Contains("ResponseStatus", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var doc = XDocument.Parse(responseContent);
                var root = doc.Root;
                if (root != null && root.Name.LocalName.Equals("ResponseStatus", StringComparison.OrdinalIgnoreCase))
                {
                    var statusCode = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("statusCode", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                    var statusString = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("statusString", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                    var subStatusCode = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("subStatusCode", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

                    if (statusCode == "1" ||
                        string.Equals(statusString, "OK", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(subStatusCode, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    // Si trae ResponseStatus pero statusCode != 1 (ej. 4 Invalid Operation, 5 badXmlFormat, 6 badXmlContent), es fallo
                    return false;
                }
            }
            catch
            {
                // Si el XML está malformado, caer al chequeo de cadenas y código HTTP
            }

            if (responseContent.Contains("<statusCode>1</statusCode>", StringComparison.OrdinalIgnoreCase) ||
                responseContent.Contains("<statusString>OK</statusString>", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// <summary>
    /// Parsea la lista completa de permisos por usuario desde ISAPI/Security/userPermission.
    /// Extrae canales permitidos (videoChannelPermissionList) y privilegios (preview, playBack, logOrStateCheck).
    /// </summary>
    public Dictionary<string, NvrUserPermissionDto> ParseUserPermissions(string xmlContent)
    {
        var result = new Dictionary<string, NvrUserPermissionDto>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(xmlContent)) return result;

        try
        {
            var doc = XDocument.Parse(xmlContent);
            var permElements = doc.Descendants().Where(e => 
                e.Name.LocalName.Equals("UserPermission", StringComparison.OrdinalIgnoreCase));

            foreach (var pe in permElements)
            {
                var uId = GetFirstElementValue(pe, "userID", "id");
                if (string.IsNullOrWhiteSpace(uId)) continue;

                var userType = GetFirstElementValue(pe, "userType", "type");

                var rPerm = pe.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("remotePermission", StringComparison.OrdinalIgnoreCase))
                            ?? pe.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("localPermission", StringComparison.OrdinalIgnoreCase));

                bool live = true, playback = true, logSearch = false;
                if (rPerm != null)
                {
                    var liveVal = GetFirstElementValue(rPerm, "preview");
                    if (bool.TryParse(liveVal, out var lv)) live = lv;

                    var playVal = GetFirstElementValue(rPerm, "playBack", "playback");
                    if (bool.TryParse(playVal, out var pb)) playback = pb;

                    var logVal = GetFirstElementValue(rPerm, "logOrStateCheck", "logSearch");
                    if (bool.TryParse(logVal, out var ls)) logSearch = ls;
                }

                // Canales de video autorizados
                var chElements = pe.Descendants().Where(e => 
                    e.Name.LocalName.Equals("videoChannelPermission", StringComparison.OrdinalIgnoreCase)).ToList();

                string allowedChannels = "*";
                if (chElements.Count > 0)
                {
                    var allowedList = new List<int>();
                    foreach (var ce in chElements)
                    {
                        var chId = GetFirstElementValue(ce, "id");
                        var chPrev = GetFirstElementValue(ce, "preview");
                        var chPlay = GetFirstElementValue(ce, "playBack", "playback");

                        if (int.TryParse(chId, out int idNum))
                        {
                            if (chPrev.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                chPlay.Equals("true", StringComparison.OrdinalIgnoreCase))
                            {
                                allowedList.Add(idNum);
                            }
                        }
                    }

                    if (allowedList.Count == 0)
                    {
                        allowedChannels = ""; // Sin cámaras autorizadas
                    }
                    else if (allowedList.Count < chElements.Count)
                    {
                        allowedChannels = string.Join(",", allowedList.Distinct().OrderBy(x => x));
                    }
                    else
                    {
                        allowedChannels = "*"; // Todas las cámaras del grabador
                    }
                }

                result[uId] = new NvrUserPermissionDto
                {
                    UserId = uId,
                    UserType = userType,
                    AllowLive = live,
                    AllowPlayback = playback,
                    AllowLogSearch = logSearch,
                    AllowedChannels = allowedChannels
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando permisos de usuario desde ISAPI/Security/userPermission");
        }

        return result;
    }

    /// <summary>
    /// Construye la descripción de búsqueda de logs para ISAPI/ContentMgmt/logSearch.
    /// Asegura el prefijo de dominio requerido por el firmware de Hikvision, formato limpio y paginación.
    /// </summary>
    public string BuildLogSearchXml(
        DateTime startUtc,
        DateTime endUtc,
        string metaId = "log.hikvision.com/operation",
        int maxResults = 1000,
        int searchResultPosition = 0,
        string? searchId = null,
        string? xmlNamespace = null)
    {
        // Asegurar que metaId tenga un dominio válido reconocido por el firmware de Hikvision,
        // respetando dominios heredados como log.std-cgi.com / log.psialliance.org / log.com en DVRs V3.3.x.
        string formattedMetaId = metaId;
        if (formattedMetaId.StartsWith("log.", StringComparison.OrdinalIgnoreCase) &&
            !formattedMetaId.StartsWith("log.hikvision.com", StringComparison.OrdinalIgnoreCase) &&
            !formattedMetaId.StartsWith("log.std-cgi.com", StringComparison.OrdinalIgnoreCase) &&
            !formattedMetaId.StartsWith("log.psialliance.org", StringComparison.OrdinalIgnoreCase) &&
            !formattedMetaId.StartsWith("log.com/", StringComparison.OrdinalIgnoreCase))
        {
            formattedMetaId = "log.hikvision.com/" + formattedMetaId.Substring(4);
        }

        var effectiveSearchId = string.IsNullOrWhiteSpace(searchId)
            ? Guid.NewGuid().ToString("D")
            : searchId;

        XNamespace ns = !string.IsNullOrWhiteSpace(xmlNamespace) ? XNamespace.Get(xmlNamespace) : HikvisionNamespace;

        var root = new XElement(ns + "CMSearchDescription",
            new XAttribute("version", "1.0"),
            new XElement(ns + "searchID", effectiveSearchId),
            new XElement(ns + "metaId", formattedMetaId),
            new XElement(ns + "timeSpanList",
                new XElement(ns + "timeSpan",
                    new XElement(ns + "startTime", startUtc.ToString("yyyy-MM-ddTHH:mm:ssZ")),
                    new XElement(ns + "endTime", endUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"))
                )
            ),
            new XElement(ns + "searchResultPosition", Math.Max(0, searchResultPosition)),
            new XElement(ns + "maxResults", maxResults)
        );

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Parsea la respuesta XML de logs del NVR extrayendo eventos de seguridad, gestión de usuarios,
    /// reproducción de grabaciones (Playback), descargas y canales/cámaras afectados.
    /// </summary>
    public List<SecurityLogEventDto> ParseSecurityLogs(string xmlContent)
    {
        var logs = new List<SecurityLogEventDto>();
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var logElements = doc.Descendants().Where(e => 
                e.Name.LocalName.Equals("logDescriptor", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.Equals("logItem", StringComparison.OrdinalIgnoreCase)).ToList();

            if (logElements.Count == 0)
            {
                logElements = doc.Descendants().Where(e =>
                    e.Name.LocalName.Equals("searchMatchItem", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.LocalName.Equals("Log", StringComparison.OrdinalIgnoreCase)).ToList();
            }

            foreach (var elem in logElements)
            {
                var timeStr = GetFirstElementValue(elem, "StartDateTime", "startDateTime", "time", "dateTime", "logTime", "startTime");
                var timestamp = DateTime.Now;
                if (!string.IsNullOrWhiteSpace(timeStr))
                {
                    // Los grabadores Hikvision devuelven la hora local del equipo seguida de un sufijo literal 'Z'
                    var cleanTime = timeStr.Trim();
                    if (cleanTime.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                    {
                        cleanTime = cleanTime[..^1];
                    }

                    if (DateTime.TryParseExact(cleanTime, "yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var parsedExact))
                    {
                        timestamp = DateTime.SpecifyKind(parsedExact, DateTimeKind.Local);
                    }
                    else if (DateTime.TryParse(cleanTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var parsedGen))
                    {
                        timestamp = DateTime.SpecifyKind(parsedGen, DateTimeKind.Local);
                    }
                }

                var metaId = GetFirstElementValue(elem, "metaId", "metaID");
                var major = GetFirstElementValue(elem, "majorType", "major", "type");
                var minor = GetFirstElementValue(elem, "minorType", "minor", "subType");

                if (!string.IsNullOrWhiteSpace(metaId))
                {
                    var parts = metaId.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    int lastIdx = parts.Length - 1;
                    if (lastIdx >= 2 && int.TryParse(parts[lastIdx], out _))
                    {
                        // Ignorar sufijo numérico de canal en firmwares V3.3.x (ej: log.com/Operation/remoteCfgPara/1)
                        lastIdx--;
                    }

                    if (lastIdx >= 1)
                    {
                        if (string.IsNullOrWhiteSpace(minor)) minor = parts[lastIdx];
                        if (string.IsNullOrWhiteSpace(major)) major = parts[lastIdx - 1];
                    }
                    else if (lastIdx == 0 && string.IsNullOrWhiteSpace(minor))
                    {
                        minor = parts[0];
                    }
                }

                var user = GetFirstElementValue(elem, "userName", "user", "operator", "employeeNoString", "employeeNo", "userId", "clientName", "authUserName", "name");
                var ip = GetFirstElementValue(elem, "ipAddress", "remoteHostAddr", "clientAddress", "remoteIp", "ip", "clientIp");
                var paraType = GetFirstElementValue(elem, "paraType", "parameter");
                var rawDetails = GetFirstElementValue(elem, "paraType", "parameter", "description", "details", "logType", "operationType");
                var channelStr = GetFirstElementValue(elem, "localId", "channelNo", "videoInputChannel", "channel", "chanNo");

                string translatedMinor = TranslateOperationMinorType(minor, paraType);
                string details = !string.IsNullOrWhiteSpace(translatedMinor) && translatedMinor != minor && translatedMinor != paraType
                    ? translatedMinor
                    : (!string.IsNullOrWhiteSpace(rawDetails) ? rawDetails : translatedMinor);

                if (!string.IsNullOrWhiteSpace(channelStr) &&
                    int.TryParse(channelStr, out int chNum) &&
                    chNum > 0 &&
                    !details.Contains("Canal", StringComparison.OrdinalIgnoreCase))
                {
                    details = $"{details} [Cámara/Canal {chNum:D2}]";
                }

                var cleanedIp = ip.Replace("::ffff:", "").Replace("::", "").Trim();
                if (cleanedIp == "0.0.0.0")
                {
                    cleanedIp = string.Empty;
                }

                logs.Add(new SecurityLogEventDto
                {
                    MajorType = major,
                    MinorType = minor,
                    Timestamp = timestamp,
                    UserName = user,
                    RemoteIp = cleanedIp,
                    Details = details
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parseando logs de seguridad del NVR");
        }
        return logs;
    }

    private static string TranslateOperationMinorType(string? minor, string? paraType)
    {
        if (string.IsNullOrWhiteSpace(minor)) return paraType ?? string.Empty;

        return minor switch
        {
            "remoteLogin" => "Inicio de Sesión Remoto",
            "localLogin" => "Inicio de Sesión Local",
            "remoteLogout" => "Cierre de Sesión Remoto",
            "localLogout" => "Cierre de Sesión Local",
            "remotePlayByTime" or "localPlayByTime" => "Reproducción de Grabaciones por Fecha/Hora (Playback)",
            "remotePlayByFile" or "localPlayByFile" => "Reproducción de Archivo de Video (Playback)",
            "remoteBackup" or "localDump" or "remoteDownloadCfgFile" => "Exportación / Descarga de Video o Configuración",
            "remotePTZCtrl" or "localPTZCtrl" => "Movimiento / Control de Cámara PTZ",
            "remoteCfgPara" or "localCfgPara" => !string.IsNullOrWhiteSpace(paraType)
                ? (paraType.Contains("user", StringComparison.OrdinalIgnoreCase) || paraType.Contains("security", StringComparison.OrdinalIgnoreCase)
                    ? $"Creación/Modificación de Cuentas de Usuario ({paraType})"
                    : $"Modificación de Configuración ({paraType})")
                : "Modificación de Configuración del Grabador",
            "remoteUpgrade" or "localUpgrade" => "Actualización de Firmware",
            "remoteReboot" or "localReboot" or "remoteShutdown" => "Reinicio / Apagado del Grabador",
            "remoteFormatHd" or "localFormatDisk" => "Formateo de Disco Duro",
            "remoteGetStatus" or "remoteGetParm" => "Consulta de Estado Remoto",
            _ => !string.IsNullOrWhiteSpace(paraType) ? paraType : minor
        };
    }
}

