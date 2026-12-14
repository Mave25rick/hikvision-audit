using VideoRetentionPro.Domain.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Contrato para la administración de agrupaciones lógicas o regionales de sucursales.
/// </summary>
public interface IStoreGroupService
{
    Task<List<StoreGroupEntity>> GetAllGroupsAsync();
    Task CreateGroupAsync(StoreGroupEntity group);
    Task UpdateGroupAsync(StoreGroupEntity group);
    Task DeleteGroupAsync(int id);
    Task<int> GetStoreCountByGroupAsync(int groupId);
}
