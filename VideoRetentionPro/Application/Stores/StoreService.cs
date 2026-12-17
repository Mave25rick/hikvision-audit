using System;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.Entities;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VideoRetentionPro.Domain.Interfaces;

namespace VideoRetentionPro.Application.Stores;

/// <summary>
/// Servicio de aplicación para el alta, edición, baja y actualización de estado de conexión de sucursales.
/// </summary>
public class StoreService : BaseDbService, IStoreService
{
    private readonly ILogger<StoreService> _logger;

    public StoreService(
        IServiceScopeFactory scopeFactory,
        ILogger<StoreService> logger) : base(scopeFactory)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<List<StoreEntity>> GetAllStoresAsync()
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.Stores.Include(s => s.Group).AsNoTracking().ToListAsync();
        });
    }

    public async Task CreateStoreAsync(StoreEntity store)
    {
        await ExecuteWithContextAsync(async context =>
        {
            if (await context.Stores.AnyAsync(s => s.Id == store.Id))
            {
                throw new InvalidOperationException($"La tienda con ID {store.Id} ya existe.");
            }

            store.CreatedAt = DateTime.UtcNow;
            store.UpdatedAt = DateTime.UtcNow;
            context.Stores.Add(store);
            await context.SaveChangesAsync();
            
            _logger.LogInformation("Tienda {StoreId} creada.", store.Id);
        });
    }

    public async Task UpdateStoreAsync(StoreEntity store)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var existing = await context.Stores.FindAsync(store.Id);
            if (existing == null) throw new KeyNotFoundException($"Tienda {store.Id} no encontrada.");

            existing.Name = store.Name;
            existing.GroupId = store.GroupId;
            existing.DeviceType = string.IsNullOrWhiteSpace(store.DeviceType) ? "NVR" : store.DeviceType;
            existing.Ip = store.Ip;
            existing.Port = store.Port;
            existing.Username = store.Username;
            if (!string.IsNullOrEmpty(store.Password))
            {
                existing.Password = store.Password;
            }
            existing.Protocol = store.Protocol;
            existing.Enabled = store.Enabled;
            existing.UpdatedAt = DateTime.UtcNow;

            await context.SaveChangesAsync();
            _logger.LogInformation("Tienda {StoreId} actualizada.", store.Id);
        });
    }

    public async Task DeleteStoreAsync(string id)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var store = await context.Stores.FindAsync(id);
            if (store != null)
            {
                context.Stores.Remove(store);
                await context.SaveChangesAsync();
                _logger.LogInformation("Tienda {StoreId} eliminada.", id);
            }
        });
    }



    public async Task UpdateStoreStatusAsync(string id, bool isOnline, int? sessionCount = null)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var now = DateTime.UtcNow;

            if (sessionCount.HasValue)
            {
                await context.Stores
                    .Where(s => s.Id == id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.IsOnline, isOnline)
                        .SetProperty(x => x.LastOnlineCheck, now)
                        .SetProperty(x => x.ActiveSessionCount, sessionCount));
            }
            else
            {
                await context.Stores
                    .Where(s => s.Id == id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.IsOnline, isOnline)
                        .SetProperty(x => x.LastOnlineCheck, now));
            }
        });
    }
}
