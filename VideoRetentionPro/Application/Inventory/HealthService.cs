using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VideoRetentionPro.Application.Common;

namespace VideoRetentionPro.Application.Inventory;

/// <summary>
/// Una alerta de salud del parque de equipos.
/// </summary>
public class HealthAlert
{
    public string Severity { get; set; } = "";     // Alta, Media
    public string Category { get; set; } = "";      // Grabador, Cámara, Disco
    public string StoreName { get; set; } = "";
    public string Item { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// Calcula alertas de salud a partir del inventario persistido (último escaneo), sin
/// necesidad de conectarse a los NVR. Detecta cámaras sin señal o no detectadas, discos
/// en estado anómalo y grabadores no detectados.
/// </summary>
public class HealthService : BaseDbService
{
    public HealthService(IServiceScopeFactory scopeFactory) : base(scopeFactory)
    {
    }

    public Task<List<HealthAlert>> GetAlertsAsync()
    {
        return ExecuteWithContextAsync(async context =>
        {
            var storeNames = await context.Stores.AsNoTracking()
                .ToDictionaryAsync(s => s.Id, s => s.Name);
            string StoreName(string id) => storeNames.TryGetValue(id, out var n) ? n : id;

            var alerts = new List<HealthAlert>();

            // Grabadores no detectados en el último escaneo (filtrado directo en SQL)
            var recorders = await context.NvrDevices.AsNoTracking()
                .Where(r => !r.IsRetired && !r.IsCurrentlyDetected && context.Stores.Any(s => s.Id == r.StoreId))
                .ToListAsync();
            foreach (var r in recorders)
            {
                alerts.Add(new HealthAlert
                {
                    Severity = "Alta",
                    Category = "Grabador",
                    StoreName = StoreName(r.StoreId),
                    Item = string.IsNullOrWhiteSpace(r.DeviceName) ? r.Model : r.DeviceName,
                    Detail = "No detectado en el último escaneo",
                    LastSeen = r.LastSeen
                });
            }

            // Cámaras: no detectadas (alta) o sin señal (media), filtrado directo en SQL
            var cameras = await context.CameraInventory.AsNoTracking()
                .Where(c => !c.IsRetired && (!c.IsCurrentlyDetected || !c.IsOnline) && context.Stores.Any(s => s.Id == c.StoreId))
                .ToListAsync();
            foreach (var c in cameras)
            {
                var item = $"Canal {c.ChannelNumber}" +
                           (string.IsNullOrWhiteSpace(c.ChannelName) ? "" : $" · {c.ChannelName}");

                if (!c.IsCurrentlyDetected)
                    alerts.Add(new HealthAlert
                    {
                        Severity = "Alta",
                        Category = "Cámara",
                        StoreName = StoreName(c.StoreId),
                        Item = item,
                        Detail = "No detectada en el último escaneo",
                        LastSeen = c.LastSeen
                    });
                else if (!c.IsOnline)
                    alerts.Add(new HealthAlert
                    {
                        Severity = "Media",
                        Category = "Cámara",
                        StoreName = StoreName(c.StoreId),
                        Item = item,
                        Detail = "Sin señal de video",
                        LastSeen = c.LastSeen
                    });
            }

            // Discos: estado anómalo, desgaste >= 4 años o no detectado
            var disks = await context.DiskInventory.AsNoTracking()
                .Where(d => !d.IsRetired && context.Stores.Any(s => s.Id == d.StoreId))
                .ToListAsync();
            foreach (var d in disks)
            {
                var status = (d.Status ?? "").Trim().ToLowerInvariant();
                bool healthy = status is "" or "ok" or "normal" or "idle" or "sleeping" or "standby";

                if (!d.IsCurrentlyDetected)
                {
                    alerts.Add(new HealthAlert
                    {
                        Severity = "Alta",
                        Category = "Disco",
                        StoreName = StoreName(d.StoreId),
                        Item = $"Slot {d.SlotId}",
                        Detail = "No detectado en el último escaneo",
                        LastSeen = d.LastSeen
                    });
                }
                else if (!healthy)
                {
                    alerts.Add(new HealthAlert
                    {
                        Severity = "Alta",
                        Category = "Disco",
                        StoreName = StoreName(d.StoreId),
                        Item = $"Slot {d.SlotId}",
                        Detail = $"Estado anómalo: {d.Status}",
                        LastSeen = d.LastSeen
                    });
                }
                else if (d.PowerOnHours is >= 35040) // >= 4 años de operación continua 24/7
                {
                    alerts.Add(new HealthAlert
                    {
                        Severity = "Media",
                        Category = "Disco",
                        StoreName = StoreName(d.StoreId),
                        Item = $"Slot {d.SlotId}",
                        Detail = $"Desgaste preventivo: {d.PowerOnHours.Value / 24:N0} días ({d.PowerOnHours.Value / 8760.0:F1} años) de uso continuo",
                        LastSeen = d.LastSeen
                    });
                }
            }

            return alerts
                .OrderBy(a => a.Severity == "Alta" ? 0 : 1)
                .ThenBy(a => a.StoreName)
                .ThenBy(a => a.Category)
                .ToList();
        });
    }
}
