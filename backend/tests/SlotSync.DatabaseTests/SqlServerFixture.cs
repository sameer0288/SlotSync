using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Infrastructure.Persistence;
using Testcontainers.MsSql;

namespace SlotSync.DatabaseTests;

/// <summary>
/// Real SQL Server 2022 for tests that SQLite can't prove: row locks, isolation, CHECK/unique constraints, migrations.
///  - SLOTSYNC_TEST_SQLSERVER set (e.g. your local dev container): a throw-away database is created on that server
///    and dropped at the end. Your SlotSync database is never touched.
///  - Otherwise: Testcontainers starts a disposable SQL Server container (needs Docker; this is what CI uses).
/// The schema always comes from the REAL migrations, so a broken migration fails here.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;
    private string _connectionString = "";

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("SLOTSYNC_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(external))
        {
            _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
            await _container.StartAsync();
            external = _container.GetConnectionString();
        }
        _connectionString = new SqlConnectionStringBuilder(external) { InitialCatalog = $"SlotSync_Test_{Guid.NewGuid():N}" }.ConnectionString;

        await using var db = NewContext();
        await db.Database.MigrateAsync();
        await RbacSeeder.SyncAsync(db);
    }

    // A fresh context per "request", exactly like the API's scoped DbContext. Same retry strategy as production.
    public AppDbContext NewContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(_connectionString, o => o.EnableRetryOnFailure(3))
        .Options);

    public async Task DisposeAsync()
    {
        await using (var db = NewContext()) await db.Database.EnsureDeletedAsync(); // only ever the SlotSync_Test_<guid> database
        if (_container is not null) await _container.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sql-server";
}

internal sealed class TestUser(Guid id, params string[] permissions) : ICurrentUser
{
    public Guid? UserId => id;
    public bool Has(string permission) => permissions.Contains(permission);
    public IReadOnlyCollection<int> AssignedWarehouseIds => [];
}

internal sealed class ApprovingGateway : IPaymentGateway
{
    public string Name => "test";
    public Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken ct) => Task.FromResult(new GatewayResult(true, "ch", null));
    public Task<GatewayResult> RefundAsync(string providerReference, long amountMinor, string idempotencyKey, CancellationToken ct) =>
        Task.FromResult(new GatewayResult(true, "rf", null));
}
