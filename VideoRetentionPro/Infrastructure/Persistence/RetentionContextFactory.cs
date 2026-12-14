using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace VideoRetentionPro.Infrastructure.Persistence;

/// <summary>
/// Fábrica usada SOLO en tiempo de diseño por las herramientas de EF Core (migraciones).
/// Evita que 'dotnet ef' arranque el host completo de la aplicación (que valida toda la
/// gráfica de DI). La cadena de conexión es un marcador de posición: al generar/aplicar
/// migraciones solo se necesita saber el proveedor (SQL Server), no conectarse realmente.
/// En ejecución normal la app sigue usando la configuración de appsettings.json.
/// </summary>
public class RetentionContextFactory : IDesignTimeDbContextFactory<RetentionContext>
{
    public RetentionContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RetentionContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=HkDB_Design;Trusted_Connection=True;")
            .Options;

        return new RetentionContext(options);
    }
}
