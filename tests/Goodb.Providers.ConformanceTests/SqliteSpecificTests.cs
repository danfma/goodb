using Goodb.Abstractions.Providers;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// SQLite-specific behavior (no Docker): JSON-as-TEXT affinity round-trip, and per-store in-memory isolation
/// (each harness is a distinct shared in-memory database — 005 D12 clean-store-per-case).
/// </summary>
public sealed class SqliteSpecificTests
{
    [Test]
    public async Task Json_value_round_trips_as_text()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        var id = Guid.NewGuid();
        const string json = "{\"k\":1,\"items\":[\"a\",\"b\"]}";

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            await session.CreateDocument(id, json);
        }

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            var document = await session.GetAsync(new DocumentKey(id));
            await Assert.That(document).IsNotNull();
            await Assert.That(document!.Data).IsEqualTo(json);
        }
    }

    [Test]
    public async Task In_memory_stores_are_isolated_per_harness()
    {
        await using var first = await ProviderHarness.CreateAsync("sqlite");
        await using var second = await ProviderHarness.CreateAsync("sqlite");
        var id = Guid.NewGuid();

        await using (var session = await first.Factory.OpenSessionAsync())
        {
            await session.CreateWidget(id, "only-in-first", 1);
        }

        await using (var session = await second.Factory.OpenSessionAsync())
        {
            var widget = await session.GetAsync(new WidgetKey(id));
            await Assert.That(widget).IsNull();
        }
    }

    // A database in memory is held open by its source, which would create a file that only has the word in its path.
    [Test]
    public async Task A_file_with_memory_in_its_path_is_no_database_in_memory()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-memory-");

        try
        {
            var file = Path.Combine(directory.FullName, "mode=memory.db");
            await using var plain = GoodbSqlite.CreateDataSource($"Data Source={file}");
            await using var uri = GoodbSqlite.CreateDataSource($"Data Source=file:{file}");

            await Assert.That(File.Exists(file)).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments("Data Source={0};Mode=Memory;Cache=Shared;Pooling=False")]
    [Arguments("Data Source=file:{0}?mode=memory&cache=shared;Pooling=False")]
    public async Task A_shared_database_in_memory_lives_as_long_as_its_source(string form)
    {
        await using var source = GoodbSqlite.CreateDataSource(
            form.Replace("{0}", "kept_" + Guid.NewGuid().ToString("N"))
        );

        await using (var session = await source.OpenAsync())
        {
            await session.ExecuteAsync(
                new AdmittedStatement(new("CREATE TABLE kept (id INTEGER)"))
            );
        }

        await using (var session = await source.OpenAsync())
        {
            await session.ExecuteAsync(new AdmittedStatement(new("INSERT INTO kept VALUES (1)")));
        }
    }
}
