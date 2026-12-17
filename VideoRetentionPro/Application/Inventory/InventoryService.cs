using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Infrastructure.Persistence;

namespace VideoRetentionPro.Application.Inventory;

/// <summary>
/// Resultado de un escaneo de inventario de una tienda.
/// </summary>
public class InventoryScanResult
{
    public string StoreId { get; set; } = string.Empty;
    public bool Reachable { get; set; }
    public string? Message { get; set; }
    public int CamerasDetected { get; set; }
    public int DisksDetected { get; set; }
    public bool RecorderDetected { get; set; }
}

/// <summary>
/// Inventario persistido de una tienda (para mostrar/exportar).
/// </summary>
public class StoreInventory
{
    public List<NvrDeviceEntity> Recorders { get; set; } = new();
    public List<CameraInventoryEntity> Cameras { get; set; } = new();
    public List<DiskInventoryEntity> Disks { get; set; } = new();
}

/// <summary>
/// Edición manual de un elemento del inventario (para datos que el equipo no expone por API).
/// Los campos nulos no se tocan; los vacíos sí se guardan (permite limpiar).
/// </summary>
public record ManualEdit(string Id, string? Serial, string? Model, string? Notes);

/// <summary>
/// Descubre el equipo de una tienda (grabador, cámaras, discos) por la API de Hikvision y
/// lo persiste como inventario. El escaneo hace UPSERT, nunca DELETE: si un equipo está caído
/// en un escaneo posterior, su fila se conserva con los últimos datos conocidos y se marca
/// como "no detectado". Un cambio de número de serie retira el registro anterior (historial)
/// y crea uno nuevo.
/// </summary>
public class InventoryService : BaseDbService
{
    private readonly IHikvisionApiService _apiService;
    private readonly ILogger<InventoryService> _logger;

    public InventoryService(
        IServiceScopeFactory scopeFactory,
        IHikvisionApiService apiService,
        ILogger<InventoryService> logger) : base(scopeFactory)
    {
        _apiService = apiService ?? throw new ArgumentNullException(nameof(apiService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Devuelve el inventario persistido de una tienda (incluye equipos retirados para historial).
    /// </summary>
    public Task<StoreInventory> GetInventoryAsync(string storeId)
    {
        return ExecuteWithContextAsync(async context =>
        {
            return new StoreInventory
            {
                Recorders = await context.NvrDevices.AsNoTracking()
                    .Where(d => d.StoreId == storeId)
                    .OrderByDescending(d => d.IsCurrentlyDetected).ThenByDescending(d => d.LastSeen)
                    .ToListAsync(),
                Cameras = await context.CameraInventory.AsNoTracking()
                    .Where(c => c.StoreId == storeId)
                    .OrderBy(c => c.ChannelNumber).ThenByDescending(c => c.LastSeen)
                    .ToListAsync(),
                Disks = await context.DiskInventory.AsNoTracking()
                    .Where(d => d.StoreId == storeId)
                    .OrderBy(d => d.SlotId).ThenByDescending(d => d.LastSeen)
                    .ToListAsync()
            };
        });
    }

    /// <summary>
    /// Devuelve el inventario persistido completo de todas las tiendas (grabadores, cámaras y discos).
    /// </summary>
    public Task<StoreInventory> GetAllInventoryAsync()
    {
        return ExecuteWithContextAsync(async context =>
        {
            return new StoreInventory
            {
                Recorders = await context.NvrDevices.AsNoTracking()
                    .OrderByDescending(d => d.IsCurrentlyDetected).ThenByDescending(d => d.LastSeen)
                    .ToListAsync(),
                Cameras = await context.CameraInventory.AsNoTracking()
                    .OrderBy(c => c.StoreId).ThenBy(c => c.ChannelNumber).ThenByDescending(c => c.LastSeen)
                    .ToListAsync(),
                Disks = await context.DiskInventory.AsNoTracking()
                    .OrderBy(d => d.StoreId).ThenBy(d => d.SlotId).ThenByDescending(d => d.LastSeen)
                    .ToListAsync()
            };
        });
    }

    /// <summary>
    /// Aplica ediciones manuales (serie, modelo, notas) a cámaras, discos y grabadores.
    /// Pensado para datos que el equipo no entrega por API. Persisten y no los pisa un
    /// rescaneo, salvo que el equipo empiece a reportar ese dato.
    /// </summary>
    public Task ApplyManualEditsAsync(
        IEnumerable<ManualEdit> cameras,
        IEnumerable<ManualEdit> disks,
        IEnumerable<ManualEdit> recorders)
    {
        return ExecuteWithContextAsync(async context =>
        {
            var camList = cameras?.ToList() ?? [];
            if (camList.Count > 0)
            {
                var camIds = camList.Select(e => e.Id).Distinct().ToList();
                var camMap = await context.CameraInventory.Where(c => camIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
                foreach (var edit in camList)
                {
                    if (!camMap.TryGetValue(edit.Id, out var entity)) continue;
                    if (edit.Serial != null) entity.SerialNumber = edit.Serial;
                    if (edit.Model != null) entity.Model = edit.Model;
                    entity.Notes = edit.Notes;
                }
            }

            var diskList = disks?.ToList() ?? [];
            if (diskList.Count > 0)
            {
                var diskIds = diskList.Select(e => e.Id).Distinct().ToList();
                var diskMap = await context.DiskInventory.Where(d => diskIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id);
                foreach (var edit in diskList)
                {
                    if (!diskMap.TryGetValue(edit.Id, out var entity)) continue;
                    if (edit.Serial != null) entity.SerialNumber = edit.Serial;
                    if (edit.Model != null) entity.Model = edit.Model;
                    entity.Notes = edit.Notes;
                }
            }

            var recList = recorders?.ToList() ?? [];
            if (recList.Count > 0)
            {
                var recIds = recList.Select(e => e.Id).Distinct().ToList();
                var recMap = await context.NvrDevices.Where(r => recIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id);
                foreach (var edit in recList)
                {
                    if (!recMap.TryGetValue(edit.Id, out var entity)) continue;
                    if (edit.Serial != null) entity.SerialNumber = edit.Serial;
                    if (edit.Model != null) entity.Model = edit.Model;
                    entity.Notes = edit.Notes;
                }
            }

            await context.SaveChangesAsync();
        });
    }

    /// <summary>
    /// Elimina de la base de datos canales fantasma (puertos vacíos sin cámara física real,
    /// sin señal, sin notas manuales, sin número de serie y con nombres de fábrica por defecto).
    /// </summary>
    public Task<int> CleanupGhostCamerasAsync(string storeId)
    {
        return ExecuteWithContextAsync(async context =>
        {
            var cameras = await context.CameraInventory
                .Where(c => c.StoreId == storeId && !c.IsRetired)
                .ToListAsync();

            var ghosts = cameras.Where(c =>
                !c.IsOnline &&
                (string.IsNullOrWhiteSpace(c.SerialNumber) || c.SerialNumber == "-") &&
                string.IsNullOrWhiteSpace(c.Notes) &&
                (string.IsNullOrWhiteSpace(c.Model) || c.Model == "-") &&
                Infrastructure.Hikvision.Parsing.HikvisionXmlParser.IsDefaultChannelName(c.ChannelName, c.ChannelNumber)
            ).ToList();

            if (ghosts.Count > 0)
            {
                context.CameraInventory.RemoveRange(ghosts);
                await context.SaveChangesAsync();
                _logger.LogInformation("Inventario: eliminados {Count} canales fantasmas en tienda {StoreId}", ghosts.Count, storeId);
            }

            return ghosts.Count;
        });
    }

    /// <summary>
    /// Elimina una cámara específica del inventario manualmente.
    /// </summary>
    public Task DeleteCameraAsync(string cameraId)
    {
        return ExecuteWithContextAsync(async context =>
        {
            var entity = await context.CameraInventory.FindAsync(cameraId);
            if (entity != null)
            {
                context.CameraInventory.Remove(entity);
                await context.SaveChangesAsync();
                _logger.LogInformation("Inventario: eliminada cámara {Id} ({Name})", cameraId, entity.ChannelName);
            }
        });
    }

    /// <summary>
    /// Escanea una tienda y actualiza su inventario. Si el grabador no responde, NO modifica
    /// el inventario existente (se conserva intacto) y devuelve Reachable = false.
    /// </summary>
    public async Task<InventoryScanResult> ScanStoreAsync(StoreEntity store, CancellationToken cancellationToken = default)
    {
        var result = new InventoryScanResult { StoreId = store.Id };

        NvrDeviceInfo deviceInfo;
        List<CameraDescriptor> cameras;
        List<HddInfo> disks;

        try
        {
            var client = _apiService.CreateAuthenticatedClient(NvrConfig.FromStore(store));

            if (!await _apiService.ValidateConnectionAsync(client, cancellationToken))
            {
                _logger.LogInformation("Inventario: tienda {StoreId} no accesible; inventario conservado sin cambios.", store.Id);
                result.Reachable = false;
                result.Message = "El grabador no respondió. El inventario existente se conservó sin cambios.";
                return result;
            }

            deviceInfo = await _apiService.GetDeviceInfoAsync(client, cancellationToken);
            cameras = await _apiService.GetCamerasAsync(client, cancellationToken);
            disks = await _apiService.GetStorageStatusAsync(client, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Inventario: fallo escaneando tienda {StoreId}: {Msg}", store.Id, ex.Message);
            result.Reachable = false;
            result.Message = $"Error durante el escaneo: {ex.Message}";
            return result;
        }

        var now = DateTime.UtcNow;
        await ExecuteWithContextAsync(async context =>
        {
            UpsertRecorder(context, store.Id, deviceInfo, now);
            UpsertCameras(context, store.Id, cameras, now);
            UpsertDisks(context, store.Id, disks, now);
            await context.SaveChangesAsync();
        });

        result.Reachable = true;
        result.RecorderDetected = !string.IsNullOrWhiteSpace(deviceInfo.SerialNumber) || !string.IsNullOrWhiteSpace(deviceInfo.Model);
        result.CamerasDetected = cameras.Count;
        result.DisksDetected = disks.Count;
        _logger.LogInformation("Inventario tienda {StoreId}: grabador={Rec}, cámaras={Cams}, discos={Disks}",
            store.Id, result.RecorderDetected, result.CamerasDetected, result.DisksDetected);
        return result;
    }

    private void UpsertRecorder(RetentionContext context, string storeId, NvrDeviceInfo info, DateTime now)
    {
        var active = context.NvrDevices.Where(d => d.StoreId == storeId && !d.IsRetired).ToList();
        var hasSerial = !string.IsNullOrWhiteSpace(info.SerialNumber);

        NvrDeviceEntity? match = hasSerial
            ? active.FirstOrDefault(d => d.SerialNumber == info.SerialNumber)
            : active.OrderByDescending(d => d.LastSeen).FirstOrDefault();

        if (match == null && hasSerial && active.Count > 0)
        {
            // Serie distinta: el grabador fue reemplazado -> retiramos el anterior (historial).
            foreach (var old in active)
            {
                old.IsRetired = true;
                old.IsCurrentlyDetected = false;
            }
        }

        if (match == null)
        {
            context.NvrDevices.Add(new NvrDeviceEntity
            {
                StoreId = storeId,
                SerialNumber = info.SerialNumber,
                Model = info.Model,
                FirmwareVersion = info.FirmwareVersion,
                MacAddress = info.MacAddress,
                DeviceName = info.DeviceName,
                DeviceType = info.DeviceType,
                HardwareVersion = info.HardwareVersion,
                FirstSeen = now,
                LastSeen = now,
                IsCurrentlyDetected = true
            });
            return;
        }

        // Actualizar en sitio (no sobrescribimos la serie con vacío si no se pudo leer).
        if (hasSerial) match.SerialNumber = info.SerialNumber;
        if (!string.IsNullOrWhiteSpace(info.Model)) match.Model = info.Model;
        if (!string.IsNullOrWhiteSpace(info.FirmwareVersion)) match.FirmwareVersion = info.FirmwareVersion;
        if (!string.IsNullOrWhiteSpace(info.MacAddress)) match.MacAddress = info.MacAddress;
        if (!string.IsNullOrWhiteSpace(info.DeviceName)) match.DeviceName = info.DeviceName;
        if (!string.IsNullOrWhiteSpace(info.DeviceType)) match.DeviceType = info.DeviceType;
        if (!string.IsNullOrWhiteSpace(info.HardwareVersion)) match.HardwareVersion = info.HardwareVersion;
        match.LastSeen = now;
        match.IsCurrentlyDetected = true;
        match.IsRetired = false;
    }

    private void UpsertCameras(RetentionContext context, string storeId, List<CameraDescriptor> cameras, DateTime now)
    {
        var active = context.CameraInventory.Where(c => c.StoreId == storeId && !c.IsRetired).ToList();
        var seen = new HashSet<string>();

        foreach (var cam in cameras)
        {
            var onChannel = active.Where(c => c.ChannelNumber == cam.ChannelNumber).ToList();
            var hasSerial = !string.IsNullOrWhiteSpace(cam.SerialNumber);

            CameraInventoryEntity? match = hasSerial
                ? onChannel.FirstOrDefault(c => c.SerialNumber == cam.SerialNumber)
                : onChannel.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.SerialNumber)) ?? onChannel.FirstOrDefault();

            if (match == null && hasSerial)
            {
                // Cámara reemplazada en este canal: retiramos las que tuvieran otra serie.
                foreach (var old in onChannel.Where(c => c.SerialNumber != cam.SerialNumber))
                {
                    old.IsRetired = true;
                    old.IsCurrentlyDetected = false;
                }
            }

            if (match == null)
            {
                var entity = new CameraInventoryEntity
                {
                    StoreId = storeId,
                    ChannelNumber = cam.ChannelNumber,
                    ChannelName = cam.Name,
                    CameraType = cam.CameraType,
                    Model = cam.Model,
                    SerialNumber = cam.SerialNumber,
                    IpAddress = cam.IpAddress,
                    FirmwareVersion = cam.FirmwareVersion,
                    IsOnline = cam.IsOnline,
                    FirstSeen = now,
                    LastSeen = now,
                    IsCurrentlyDetected = true
                };
                context.CameraInventory.Add(entity);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(cam.Name))
            {
                if (string.IsNullOrWhiteSpace(match.ChannelName) || !Infrastructure.Hikvision.Parsing.HikvisionXmlParser.IsDefaultChannelName(cam.Name, cam.ChannelNumber))
                {
                    match.ChannelName = cam.Name;
                }
            }
            if (!string.IsNullOrWhiteSpace(cam.CameraType) && cam.CameraType != "Unknown") match.CameraType = cam.CameraType;
            if (!string.IsNullOrWhiteSpace(cam.Model)) match.Model = cam.Model;
            if (hasSerial) match.SerialNumber = cam.SerialNumber;
            if (!string.IsNullOrWhiteSpace(cam.IpAddress)) match.IpAddress = cam.IpAddress;
            if (!string.IsNullOrWhiteSpace(cam.FirmwareVersion)) match.FirmwareVersion = cam.FirmwareVersion;
            match.IsOnline = cam.IsOnline;
            match.LastSeen = now;
            match.IsCurrentlyDetected = true;
            match.IsRetired = false;
            seen.Add(match.Id);
        }

        // Purgar automáticamente canales fantasma que existían en la base de datos de escaneos anteriores
        // (canales que no vinieron en este escaneo, están sin señal, sin serie, sin modelo, sin notas y con nombre genérico de fábrica).
        var ghostsInDb = active.Where(c =>
            !seen.Contains(c.Id) &&
            !c.IsOnline &&
            (string.IsNullOrWhiteSpace(c.SerialNumber) || c.SerialNumber == "-") &&
            (string.IsNullOrWhiteSpace(c.Model) || c.Model == "-") &&
            string.IsNullOrWhiteSpace(c.Notes) &&
            Infrastructure.Hikvision.Parsing.HikvisionXmlParser.IsDefaultChannelName(c.ChannelName, c.ChannelNumber)
        ).ToList();

        if (ghostsInDb.Count > 0)
        {
            context.CameraInventory.RemoveRange(ghostsInDb);
            foreach (var g in ghostsInDb)
            {
                active.Remove(g);
            }
            _logger.LogInformation("Inventario: purgados automáticamente {Count} canales fantasmas en tienda {StoreId}", ghostsInDb.Count, storeId);
        }

        // Cámaras activas reales que no aparecieron en este escaneo: se conservan, marcadas no detectadas.
        foreach (var cam in active)
        {
            if (!seen.Contains(cam.Id) && cam.IsCurrentlyDetected)
                cam.IsCurrentlyDetected = false;
        }
    }

    private void UpsertDisks(RetentionContext context, string storeId, List<HddInfo> disks, DateTime now)
    {
        var active = context.DiskInventory.Where(d => d.StoreId == storeId && !d.IsRetired).ToList();
        var seen = new HashSet<string>();

        foreach (var disk in disks)
        {
            var onSlot = active.Where(d => d.SlotId == disk.Id).ToList();
            var hasSerial = !string.IsNullOrWhiteSpace(disk.SerialNumber);

            DiskInventoryEntity? match = hasSerial
                ? onSlot.FirstOrDefault(d => d.SerialNumber == disk.SerialNumber)
                : onSlot.FirstOrDefault(d => string.IsNullOrWhiteSpace(d.SerialNumber)) ?? onSlot.FirstOrDefault();

            if (match == null && hasSerial)
            {
                foreach (var old in onSlot.Where(d => d.SerialNumber != disk.SerialNumber))
                {
                    old.IsRetired = true;
                    old.IsCurrentlyDetected = false;
                }
            }

            if (match == null)
            {
                context.DiskInventory.Add(new DiskInventoryEntity
                {
                    StoreId = storeId,
                    SlotId = disk.Id,
                    Name = disk.Name,
                    Model = disk.Model,
                    SerialNumber = disk.SerialNumber,
                    HddType = disk.HddType,
                    Status = disk.Status,
                    CapacityMb = disk.CapacityMb,
                    PowerOnHours = disk.PowerOnHours,
                    FirstSeen = now,
                    LastSeen = now,
                    IsCurrentlyDetected = true
                });
                continue;
            }

            if (!string.IsNullOrWhiteSpace(disk.Name)) match.Name = disk.Name;
            if (!string.IsNullOrWhiteSpace(disk.Model)) match.Model = disk.Model;
            if (hasSerial) match.SerialNumber = disk.SerialNumber;
            if (!string.IsNullOrWhiteSpace(disk.HddType)) match.HddType = disk.HddType;
            if (!string.IsNullOrWhiteSpace(disk.Status)) match.Status = disk.Status;
            if (disk.CapacityMb > 0) match.CapacityMb = disk.CapacityMb;
            if (disk.PowerOnHours.HasValue) match.PowerOnHours = disk.PowerOnHours;
            match.LastSeen = now;
            match.IsCurrentlyDetected = true;
            match.IsRetired = false;
            seen.Add(match.Id);
        }

        foreach (var disk in active)
        {
            if (!seen.Contains(disk.Id) && disk.IsCurrentlyDetected)
                disk.IsCurrentlyDetected = false;
        }
    }
}
