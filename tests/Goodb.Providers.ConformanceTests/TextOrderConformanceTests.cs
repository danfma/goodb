using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Words;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the query guide says of the order of texts: each database keeps its own.</summary>
public sealed class TextOrderConformanceTests
{
    [Test]
    public async Task Order_by_and_range_filters_on_text_follow_the_database()
    {
        // With glibc: the 'en_US.utf8' of the alpine images orders as bytes do.
        await using var postgres = await ProviderHarness.StartPostgresAsync(
            "postgres:17",
            async connectionString => await GoodbPostgres.EnsureCreatedAsync(connectionString)
        );

        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT datcollate FROM pg_database WHERE datname = current_database()"
                )
            )
            .IsEquivalentTo(["en_US.utf8"]);

        var onPostgres = await Observe(postgres);
        var onSqlite = await Observe(sqlite);

        await Assert
            .That(onPostgres)
            .IsEqualTo(
                "ordered: Álvaro ana Bruno; below C: ana Bruno Álvaro; equal to ana: ana; "
                    + "equal to Ana: ; deleted below C: 3; left: "
            );

        await Assert
            .That(onSqlite)
            .IsEqualTo(
                "ordered: Bruno ana Álvaro; below C: Bruno; equal to ana: ana; "
                    + "equal to Ana: ; deleted below C: 1; left: ana Álvaro"
            );
    }

    private static async Task<string> Observe(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddWord(1, "ana");
        await session.AddWord(2, "Bruno");
        await session.AddWord(3, "Álvaro");

        var ordered = Join((await session.WordsInOrder().ToListAsync()).Select(x => x.Text));
        var below = Join((await session.WordsBelow("C").ToListAsync()).Select(x => x.Text));
        var equal = Join((await session.WordsEqual("ana").ToListAsync()).Select(x => x.Text));
        var otherCase = Join((await session.WordsEqual("Ana").ToListAsync()).Select(x => x.Text));
        var deleted = await session.RemoveWordsBelow("C");
        var left = Join((await session.WordsInOrder().ToListAsync()).Select(x => x.Text));

        return $"ordered: {ordered}; below C: {below}; equal to ana: {equal}; "
            + $"equal to Ana: {otherCase}; deleted below C: {deleted}; left: {left}";
    }

    private static string Join(IEnumerable<string> words) => string.Join(' ', words);
}
