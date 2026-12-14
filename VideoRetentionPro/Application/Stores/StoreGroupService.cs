using System;
using VideoRetentionPro.Application.Common;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VideoRetentionPro.Application.Stores;

/// <summary>
/// Servicio de aplicación para gestionar grupos de tiendas y validar unicidad de nombres.
/// </summary>
public class StoreGroupService : BaseDbService, IStoreGroupService
{
    private readonly ILogger<StoreGroupService> _logger;

    public StoreGroupService(
        IServiceScopeFactory scopeFactory,
        ILogger<StoreGroupService> logger) : base(scopeFactory)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<List<StoreGroupEntity>> GetAllGroupsAsync()
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.StoreGroups
                .AsNoTracking()
                .OrderBy(g => g.Name)
                .ToListAsync();
        });
    }

    public async Task CreateGroupAsync(StoreGroupEntity group)
    {
        await ExecuteWithContextAsync(async context =>
        {
            if (await context.StoreGroups.AnyAsync(g => g.Name == group.Name))
            {
                throw new InvalidOperationException($"Ya existe un grupo con el nombre '{group.Name}'.");
            }

            group.CreatedAt = DateTime.UtcNow;
            context.StoreGroups.Add(group);
            await context.SaveChangesAsync();

            _logger.LogInformation("Grupo '{GroupName}' creado con ID {GroupId}.", group.Name, group.Id);
        });
    }

    public async Task UpdateGroupAsync(StoreGroupEntity group)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var existing = await context.StoreGroups.FindAsync(group.Id);
            if (existing == null) throw new KeyNotFoundException($"Grupo {group.Id} no encontrado.");

            // Check name uniqueness (excluding self)
            if (await context.StoreGroups.AnyAsync(g => g.Name == group.Name && g.Id != group.Id))
            {
                throw new InvalidOperationException($"Ya existe otro grupo con el nombre '{group.Name}'.");
            }

            existing.Name = group.Name;
            existing.Description = group.Description;

            await context.SaveChangesAsync();
            _logger.LogInformation("Grupo '{GroupName}' (ID {GroupId}) actualizado.", group.Name, group.Id);
        });
    }

    public async Task DeleteGroupAsync(int id)
    {
        await ExecuteWithContextAsync(async context =>
        {
            var group = await context.StoreGroups.FindAsync(id);
            if (group != null)
            {
                context.StoreGroups.Remove(group);
                await context.SaveChangesAsync();
                _logger.LogInformation("Grupo ID {GroupId} eliminado.", id);
            }
        });
    }

    public async Task<int> GetStoreCountByGroupAsync(int groupId)
    {
        return await ExecuteWithContextAsync(async context =>
        {
            return await context.Stores.CountAsync(s => s.GroupId == groupId);
        });
    }
}
