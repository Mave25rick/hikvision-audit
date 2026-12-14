using VideoRetentionPro.Domain.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace VideoRetentionPro.Domain.Interfaces;

/// <summary>
/// Contrato de acceso y mantenimiento para la configuración y estado en red de tiendas y grabadores.
/// </summary>
public interface IStoreService
{
    Task<List<StoreEntity>> GetAllStoresAsync();
    Task CreateStoreAsync(StoreEntity store);
    Task UpdateStoreAsync(StoreEntity store);
    Task DeleteStoreAsync(string id);
    Task UpdateStoreStatusAsync(string id, bool isOnline, int? sessionCount = null);
}
