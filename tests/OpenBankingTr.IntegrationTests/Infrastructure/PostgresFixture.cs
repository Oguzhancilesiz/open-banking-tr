using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(OpenBankingTr.IntegrationTests.Infrastructure.PostgresFixture))]

namespace OpenBankingTr.IntegrationTests.Infrastructure;

/// <summary>
/// Gerçek PostgreSQL. OHVPS_TEST_PG verilmişse o sunucu, yoksa Docker'da geçici bir sunucu kullanılır.
/// Migration ve örnek veri bir kez hazırlanır, her test bu şablonun kendi kopyasında çalışır.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public static readonly DateTimeOffset StartTime = new(2027, 3, 10, 9, 0, 0, TimeSpan.Zero); // TR 12:00

    private readonly string _run = Guid.NewGuid().ToString("N")[..8];
    private readonly SemaphoreSlim _copyLock = new(1, 1);
    private PostgreSqlContainer? _container;
    private string _server = "";
    private int _count;

    private string Template => $"ohvps_{_run}_template";

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("OHVPS_TEST_PG") is { Length: > 0 } server)
        {
            _server = server;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _container.StartAsync();
            _server = _container.GetConnectionString();
        }

        await using var db = new BankDbContext(
            new DbContextOptionsBuilder<BankDbContext>().UseNpgsql(ConnectionTo(Template, pooling: false)).Options);
        await db.Database.MigrateAsync();
        await DemoData.SeedAsync(db, new PasswordHasher<Customer>(), StartTime, CancellationToken.None);
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"ohvps_{_run}_{Interlocked.Increment(ref _count)}");
        await _copyLock.WaitAsync(); // PostgreSQL aynı şablonu eş zamanlı kopyalamaz
        try
        {
            await ExecuteAsync($"CREATE DATABASE {name} TEMPLATE {Template}");
        }
        finally
        {
            _copyLock.Release();
        }

        return ConnectionTo(name, pooling: true);
    }

    public Task DropDatabaseAsync(string connectionString)
    {
        using (var connection = new NpgsqlConnection(connectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }

        return ExecuteAsync($"DROP DATABASE IF EXISTS {new NpgsqlConnectionStringBuilder(connectionString).Database} WITH (FORCE)");
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
        else
        {
            await ExecuteAsync($"DROP DATABASE IF EXISTS {Template} WITH (FORCE)");
        }

        _copyLock.Dispose();
    }

    private string ConnectionTo(string database, bool pooling) =>
        new NpgsqlConnectionStringBuilder(_server) { Database = database, Pooling = pooling, MaxPoolSize = 20 }.ConnectionString;

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionTo("postgres", pooling: false));
        await connection.OpenAsync();
#pragma warning disable CA2100 // Veritabanı adları parametre olamaz; yalnız bu sınıfın ürettiği adlar kullanılır.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
