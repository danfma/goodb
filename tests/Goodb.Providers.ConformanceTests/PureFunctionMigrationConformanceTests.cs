using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 111, FR-040: <c>@pure</c> that comes or goes is an <c>alter</c> in the files, and runs nothing for the default and
/// the index that call the function.
/// </summary>
public sealed class PureFunctionMigrationConformanceTests
{
    // Functions that both databases have, and that an index takes.
    private const string Plain = """
        module moved

        function size(value: Int): Int = "abs"
        function fold(value: String): String = "lower"

        entity Item {
          id: Int @primary
          code: String
          at: Int @default(size(-3))

          rules {
            index(fold(code))
          }
        }
        """;

    // The default and the index themselves, which are others once either is made again.
    private const string OfPostgreSql = """
        SELECT 'default ' || d.oid FROM pg_attrdef d WHERE d.adrelid = 'moved.item'::regclass
        UNION ALL
        SELECT 'index ' || i.indexrelid || ' ' || c.relfilenode
        FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = 'moved.item'::regclass
        ORDER BY 1
        """;

    private const string OfSqlite =
        "SELECT type || ' ' || name || ' ' || rootpage || ' ' || coalesce(sql, '') FROM sqlite_master WHERE tbl_name = 'moved.item' ORDER BY 1";

    [Test]
    public async Task Pure_runs_nothing_for_a_default_and_an_index()
    {
        var pure = Plain.Replace("function ", "@pure function ", StringComparison.Ordinal);

        using var project = new AuthoredProject();
        project.Create(Plain);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        var before = await MadeAsync(databases);

        // The default, the index and the index of the key.
        await Assert.That(before.PostgreSql.Count).IsEqualTo(3);

        foreach (var (schema, mark) in new[] { (pure, "@pure "), (Plain, string.Empty) })
        {
            var written = project.Create(schema);

            await Assert
                .That(written)
                .Contains($"alter {mark}function size(value: Int): Int = \"abs\"")
                .And.Contains($"alter {mark}function fold(value: String): String = \"lower\"");

            await Assert.That(project.Create(schema)).IsEqualTo(string.Empty);

            var postgreSql = project.Directory(PostgreSqlMigrationDatabase.Instance);
            var sqlite = project.Directory(SqliteMigrationDatabase.Instance);

            await Assert.That(postgreSql.Sequence.Migrations[^1].Statements).IsEmpty();
            await Assert.That(sqlite.Sequence.Migrations[^1].Statements).IsEmpty();

            await databases.ApplyAsync(postgreSql, sqlite);
            var after = await MadeAsync(databases);

            await Assert.That(after.PostgreSql.SequenceEqual(before.PostgreSql)).IsTrue();
            await Assert.That(after.Sqlite.SequenceEqual(before.Sqlite)).IsTrue();
        }
    }

    private static async Task<(
        IReadOnlyList<string> PostgreSql,
        IReadOnlyList<string> Sqlite
    )> MadeAsync(BothAsync databases) =>
        (
            await databases.PostgreSql.RowsAsync(OfPostgreSql),
            await databases.Sqlite.RowsAsync(OfSqlite)
        );
}
