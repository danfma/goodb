using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Both providers compile the sources of how a value is stored (037), and neither makes them public.</summary>
public sealed class ProviderSurfaceTests
{
    [Test]
    [Arguments(typeof(GoodbPostgres))]
    [Arguments(typeof(GoodbSqlite))]
    public async Task A_provider_exports_nothing_of_how_a_value_is_stored(Type entryPoint)
    {
        var assembly = entryPoint.Assembly;

        var stored = assembly
            .GetTypes()
            .Where(x => x.Name is "StoredText" or "StoredPrecision" or "ValueCollectionJson")
            .ToList();

        await Assert.That(stored.Count).IsEqualTo(3);
        await Assert.That(stored.Count(x => x.IsVisible)).IsEqualTo(0);
    }
}
