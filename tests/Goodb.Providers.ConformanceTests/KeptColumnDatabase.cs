using System.Globalization;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A database of either provider, with a table <c>shop.payment</c>, for what the two do alike (116).</summary>
internal sealed class KeptColumnDatabase : IAsyncDisposable
{
    private readonly AppliedDatabase? _postgres;
    private readonly SqliteAppliedDatabase? _sqlite;

    private KeptColumnDatabase(AppliedDatabase? postgres, SqliteAppliedDatabase? sqlite)
    {
        _postgres = postgres;
        _sqlite = sqlite;
    }

    private IDataSource DataSource => _postgres?.DataSource ?? _sqlite!.DataSource;

    public static async Task<KeptColumnDatabase> CreateAsync(string provider) =>
        provider == "postgres"
            ? new KeptColumnDatabase(await AppliedDatabase.CreateAsync(), null)
            : new KeptColumnDatabase(null, SqliteAppliedDatabase.Create());

    /// <summary>A table of the module, as SQL writes it.</summary>
    public string Name(string table) => _postgres is null ? $"\"shop.{table}\"" : $"shop.{table}";

    public async Task<ApplyReport> ApplyAsync(bool allowDestructive, params string[] texts) =>
        await new MigrationApplier(DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Read(texts),
            allowDestructive
        );

    public async Task AppliesAsync(params string[] texts) =>
        await Assert
            .That((await ApplyAsync(allowDestructive: true, texts)).Refusal?.Message)
            .IsNull();

    public Task ExecuteAsync(string sql) =>
        _postgres?.ExecuteAsync(sql) ?? _sqlite!.ExecuteAsync(sql);

    public Task<List<string>> RowsAsync(string sql) =>
        _postgres?.RowsAsync(sql) ?? _sqlite!.RowsAsync(sql);

    public async Task<string> PlanAsync(string sql) =>
        string.Join(
            '\n',
            await RowsAsync(
                _postgres is null
                    ? "EXPLAIN QUERY PLAN " + sql
                    : "SET enable_seqscan = off; EXPLAIN " + sql
            )
        );

    public async Task<MigrationStatus> StatusAsync(params string[] texts) =>
        _postgres is null
            ? await IndexDrift.StatusAsync(_sqlite!, texts)
            : await IndexDrift.StatusAsync(_postgres, texts);

    public async Task IsUpToDateAsync(params string[] texts)
    {
        var status = await StatusAsync(texts);

        await Assert
            .That(status.Standing)
            .IsEqualTo(Standing.UpToDate)
            .Because(string.Join('\n', status.Divergences.Select(x => x.Message)));

        await Assert.That(string.Join('\n', status.Warnings)).IsEqualTo(string.Empty);
    }

    public async Task<RecordingReport> BaselineAsync(params string[] texts)
    {
        // What the migrations of the table recorded is forgotten: a baseline is of a database without them.
        await ExecuteAsync(
            _postgres is null ? "DROP TABLE goodb_migration_history" : "DROP SCHEMA goodb CASCADE"
        );

        return await new MigrationRecorder(
            Read(texts),
            DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();
    }

    /// <summary>Gives the table, by hand, a whole number <c>top</c> with this after its type.</summary>
    public async Task MakeAgainWithAsync(string clause)
    {
        if (_postgres is not null)
        {
            await ExecuteAsync($"ALTER TABLE shop.payment ADD COLUMN top integer {clause}");

            return;
        }

        var sql = await _sqlite!.TableSqlAsync("shop.payment");
        var end = sql.LastIndexOf(')');

        await ExecuteAsync(
            $"DROP TABLE \"shop.payment\"; {sql[..end]}, top INTEGER {clause}{sql[end..]}"
        );
    }

    /// <summary>Whether it has columns that are computed when they are read, which PostgreSQL has from 18 on.</summary>
    public async Task<bool> HasVirtualColumnsAsync() =>
        _postgres is null
        || int.Parse((await RowsAsync("SHOW server_version_num"))[0], CultureInfo.InvariantCulture)
            >= 180000;

    public ValueTask DisposeAsync() => _postgres?.DisposeAsync() ?? _sqlite!.DisposeAsync();

    private PreparedDirectory Read(string[] texts) =>
        _postgres is null ? SqliteDirectory(texts) : Directory(texts);
}
