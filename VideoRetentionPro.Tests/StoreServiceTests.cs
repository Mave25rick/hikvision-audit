using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Infrastructure.Persistence;
using VideoRetentionPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FluentAssertions;
using Xunit;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace VideoRetentionPro.Tests;

/// <summary>
/// Tests para la capa de persistencia usando EF Core InMemory.
/// Se testea directamente contra RetentionContext para evitar problemas
/// con el ValueConverter de DPAPI en entorno InMemory.
/// </summary>
public class StoreServiceTests : IDisposable
{
    private readonly RetentionContext _context;

    public StoreServiceTests()
    {
        var options = new DbContextOptionsBuilder<RetentionContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new RetentionContext(options);
    }

    [Fact]
    public async Task EmptyDb_ReturnsNoStores()
    {
        var stores = await _context.Stores.ToListAsync();
        stores.Should().BeEmpty();
    }

    [Fact]
    public async Task AddStore_ThenQuery_ReturnsStore()
    {
        _context.Stores.Add(CreateTestStore("S-001", "Tienda Centro"));
        await _context.SaveChangesAsync();

        var stores = await _context.Stores.ToListAsync();
        stores.Should().HaveCount(1);
        stores[0].Name.Should().Be("Tienda Centro");
        stores[0].Ip.Should().Be("192.168.1.100");
    }

    [Fact]
    public async Task FindById_ExistingStore_ReturnsCorrect()
    {
        _context.Stores.Add(CreateTestStore("S-002", "Tienda Norte"));
        await _context.SaveChangesAsync();

        var found = await _context.Stores.FindAsync("S-002");
        found.Should().NotBeNull();
        found!.Name.Should().Be("Tienda Norte");
    }

    [Fact]
    public async Task FindById_NonExistent_ReturnsNull()
    {
        var found = await _context.Stores.FindAsync("NO-EXISTE");
        found.Should().BeNull();
    }

    [Fact]
    public async Task DeleteStore_RemovesFromDatabase()
    {
        var store = CreateTestStore("S-DEL", "Para Borrar");
        _context.Stores.Add(store);
        await _context.SaveChangesAsync();

        _context.Stores.Remove(store);
        await _context.SaveChangesAsync();

        var count = await _context.Stores.CountAsync();
        count.Should().Be(0);
    }

    [Fact]
    public async Task UpdateStoreStatus_PersistsChanges()
    {
        var store = CreateTestStore("S-STATUS", "Status Test");
        store.IsOnline = false;
        _context.Stores.Add(store);
        await _context.SaveChangesAsync();

        store.IsOnline = true;
        await _context.SaveChangesAsync();

        var updated = await _context.Stores.FindAsync("S-STATUS");
        updated!.IsOnline.Should().BeTrue();
    }

    [Fact]
    public async Task CascadeDelete_RemovesAnalysisRuns()
    {
        var store = CreateTestStore("S-CASCADE", "Cascade Test");
        _context.Stores.Add(store);
        await _context.SaveChangesAsync();

        _context.AnalysisRuns.Add(new AnalysisRunEntity
        {
            StoreId = "S-CASCADE",
            StartTime = DateTime.UtcNow,
            Status = "Completed"
        });
        await _context.SaveChangesAsync();

        _context.Stores.Remove(store);
        await _context.SaveChangesAsync();

        var runs = await _context.AnalysisRuns.CountAsync();
        runs.Should().Be(0);
    }

    [Fact]
    public async Task MultipleStores_QueryByIndex()
    {
        _context.Stores.AddRange(
            CreateTestStore("S-A", "Alfa"),
            CreateTestStore("S-B", "Beta"),
            CreateTestStore("S-C", "Charlie")
        );
        await _context.SaveChangesAsync();

        var result = await _context.Stores
            .Where(s => s.Name == "Beta")
            .FirstOrDefaultAsync();

        result.Should().NotBeNull();
        result!.Id.Should().Be("S-B");
    }

    private static StoreEntity CreateTestStore(string id, string name) => new()
    {
        Id = id,
        Name = name,
        Ip = "192.168.1.100",
        Username = "admin",
        Password = "test",
        Port = 80,
        Protocol = "http"
    };

    public void Dispose() => _context.Dispose();
}