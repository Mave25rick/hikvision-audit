using VideoRetentionPro.Domain.ValueObjects;
using VideoRetentionPro.Domain.DTOs;
using VideoRetentionPro.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using Microsoft.Extensions.Configuration;
using VideoRetentionPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace VideoRetentionPro.Infrastructure.Persistence;

public class RetentionContext : DbContext
{
    public DbSet<StoreEntity> Stores { get; set; } = null!;
    public DbSet<AnalysisRunEntity> AnalysisRuns { get; set; } = null!;
    public DbSet<ChannelResultEntity> ChannelResults { get; set; } = null!;
    public DbSet<ConsolidatedReportEntity> ConsolidatedReports { get; set; } = null!;
    public DbSet<NvrDeviceEntity> NvrDevices { get; set; } = null!;
    public DbSet<CameraInventoryEntity> CameraInventory { get; set; } = null!;
    public DbSet<DiskInventoryEntity> DiskInventory { get; set; } = null!;
    public DbSet<StoreGroupEntity> StoreGroups { get; set; } = null!;
    public DbSet<NvrUserAccountEntity> NvrUsers { get; set; } = null!;
    public DbSet<SecurityAlertEntity> SecurityAlerts { get; set; } = null!;
    public DbSet<NvrUserSessionHistoryEntity> NvrUserSessions { get; set; } = null!;

    public RetentionContext()
    {
    }

    public RetentionContext(DbContextOptions<RetentionContext> options) : base(options)
    {
    }

    private static IConfiguration? _configuration;

    /// <summary>
    /// Invalida la configuración cacheada para que la próxima instancia
    /// recargue la connection string desde appsettings.json.
    /// Llamar después de actualizar appsettings.json (ej: DatabaseConfigForm).
    /// </summary>
    public static void ResetConfiguration()
    {
        _configuration = null;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        if (!options.IsConfigured)
        {
            if (_configuration == null)
            {
                _configuration = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: false)
                    .Build();
            }
                
            options.UseSqlServer(_configuration.GetConnectionString("DefaultConnection"));
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Value Converter para encriptación de Contraseñas de NVR
        var passwordConverter = new ValueConverter<string, string>(
            v => CryptoHelper.Encrypt(v),
            v => CryptoHelper.Decrypt(v)
        );

        // Store entity configuration
        modelBuilder.Entity<StoreEntity>()
            .Property(s => s.Password)
            .HasConversion(passwordConverter);

        modelBuilder.Entity<StoreEntity>()
            .HasIndex(s => s.Name);

        // StoreGroup -> Stores (1:N, SetNull on delete)
        modelBuilder.Entity<StoreGroupEntity>()
            .HasMany(g => g.Stores)
            .WithOne(s => s.Group)
            .HasForeignKey(s => s.GroupId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<StoreGroupEntity>()
            .HasIndex(g => g.Name)
            .IsUnique();

        // AnalysisRun indexes for efficient queries
        modelBuilder.Entity<AnalysisRunEntity>()
            .HasIndex(a => a.StartTime);
        
        modelBuilder.Entity<AnalysisRunEntity>()
            .HasIndex(a => a.ValidationStatus);

        // ConsolidatedReport indexes
        modelBuilder.Entity<ConsolidatedReportEntity>()
            .HasIndex(r => r.CreatedAt);
        
        modelBuilder.Entity<ConsolidatedReportEntity>()
            .HasIndex(r => r.PeriodStart);

        // Cascade delete: deleting a store deletes its history
        modelBuilder.Entity<StoreEntity>()
            .HasMany(s => s.AnalysisRuns)
            .WithOne(a => a.Store)
            .HasForeignKey(a => a.StoreId)
            .OnDelete(DeleteBehavior.Cascade);

        // AnalysisRun -> ChannelResults (cascade)
        modelBuilder.Entity<AnalysisRunEntity>()
            .HasMany(a => a.ChannelResults)
            .WithOne(c => c.AnalysisRun)
            .HasForeignKey(c => c.AnalysisRunId)
            .OnDelete(DeleteBehavior.Cascade);
        
        // ConsolidatedReport -> AnalysisRuns (optional, SetNull on delete)
        modelBuilder.Entity<ConsolidatedReportEntity>()
            .HasMany(r => r.AnalysisRuns)
            .WithOne(a => a.ConsolidatedReport)
            .HasForeignKey(a => a.ConsolidatedReportId)
            .OnDelete(DeleteBehavior.SetNull);

        // Inventario: al borrar una tienda se borra su inventario asociado.
        modelBuilder.Entity<NvrDeviceEntity>()
            .HasOne(d => d.Store)
            .WithMany()
            .HasForeignKey(d => d.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<NvrDeviceEntity>().HasIndex(d => d.StoreId);
        modelBuilder.Entity<NvrDeviceEntity>().HasIndex(d => new { d.StoreId, d.SerialNumber });

        modelBuilder.Entity<CameraInventoryEntity>()
            .HasOne(c => c.Store)
            .WithMany()
            .HasForeignKey(c => c.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CameraInventoryEntity>().HasIndex(c => c.StoreId);
        modelBuilder.Entity<CameraInventoryEntity>().HasIndex(c => new { c.StoreId, c.ChannelNumber });

        modelBuilder.Entity<DiskInventoryEntity>()
            .HasOne(d => d.Store)
            .WithMany()
            .HasForeignKey(d => d.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<DiskInventoryEntity>().HasIndex(d => d.StoreId);
        modelBuilder.Entity<DiskInventoryEntity>().HasIndex(d => new { d.StoreId, d.SlotId });

        // Cuentas de usuarios NVR: al borrar una tienda se borran sus cuentas registradas.
        modelBuilder.Entity<NvrUserAccountEntity>()
            .HasOne(u => u.Store)
            .WithMany()
            .HasForeignKey(u => u.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<NvrUserAccountEntity>().HasIndex(u => u.StoreId);
        modelBuilder.Entity<NvrUserAccountEntity>().HasIndex(u => new { u.StoreId, u.UserName });

        // Alertas de seguridad
        modelBuilder.Entity<SecurityAlertEntity>()
            .HasOne(a => a.Store)
            .WithMany()
            .HasForeignKey(a => a.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SecurityAlertEntity>().HasIndex(a => a.StoreId);
        modelBuilder.Entity<SecurityAlertEntity>().HasIndex(a => a.DetectedAt);
        modelBuilder.Entity<SecurityAlertEntity>().HasIndex(a => a.IsResolved);

        // Historial de sesiones de usuarios NVR
        modelBuilder.Entity<NvrUserSessionHistoryEntity>()
            .HasOne(s => s.Store)
            .WithMany()
            .HasForeignKey(s => s.StoreId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<NvrUserSessionHistoryEntity>().HasIndex(s => s.StoreId);
        modelBuilder.Entity<NvrUserSessionHistoryEntity>().HasIndex(s => new { s.StoreId, s.UserName, s.IsActive });
        modelBuilder.Entity<NvrUserSessionHistoryEntity>().HasIndex(s => new { s.StoreId, s.UserName, s.LoginTime });
        modelBuilder.Entity<NvrUserSessionHistoryEntity>().HasIndex(s => s.LoginTime);
    }
}
