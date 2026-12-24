namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Runs one scenario on PostgreSQL and on SQLite, each on its own store, so that a test can assert what each
/// database answers and that both answer the same.
/// </summary>
internal static class BothProviders
{
    public static async Task<(
        IReadOnlyList<string> Postgres,
        IReadOnlyList<string> Sqlite
    )> Observe(Func<ProviderHarness, Task<IReadOnlyList<string>>> scenario)
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");

        return (await scenario(postgres), await scenario(sqlite));
    }

    public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source)
    {
        var list = new List<T>();

        await foreach (var item in source)
        {
            list.Add(item);
        }

        return list;
    }
}
