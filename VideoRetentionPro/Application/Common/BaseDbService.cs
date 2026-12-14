using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VideoRetentionPro.Infrastructure.Persistence;

namespace VideoRetentionPro.Application.Common;

/// <summary>
/// Clase base para servicios que requieren acceso a base de datos de corta duración
/// sin retener DbContext para prevenir problemas de concurrencia en subprocesos asíncronos.
/// Centraliza el uso de IServiceScopeFactory.
/// </summary>
public abstract class BaseDbService
{
    protected readonly IServiceScopeFactory ScopeFactory;

    protected BaseDbService(IServiceScopeFactory scopeFactory)
    {
        ScopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    /// <summary>
    /// Ejecuta una operación con un contexto temporal de base de datos que devuelve un resultado.
    /// </summary>
    protected async Task<T> ExecuteWithContextAsync<T>(Func<RetentionContext, Task<T>> operation)
    {
        using var scope = ScopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
        return await operation(context);
    }

    /// <summary>
    /// Ejecuta una operación con un contexto temporal de base de datos que no devuelve un resultado.
    /// </summary>
    protected async Task ExecuteWithContextAsync(Func<RetentionContext, Task> operation)
    {
        using var scope = ScopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RetentionContext>();
        await operation(context);
    }
}