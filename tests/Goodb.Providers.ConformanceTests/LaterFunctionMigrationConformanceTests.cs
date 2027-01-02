using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 126: an index and a kept column stay what they were when a later migration declares a function of the name of one
/// of the language (105) that they call.
/// </summary>
public sealed class LaterFunctionMigrationConformanceTests
{
    private const string Made = """
        module app

        create module app

        create entity Job {
          id: Int @primary; code: String; starts: DateTime; wait: Int
          slug: String @stored(lower(code)); ready: DateTime? @stored(starts + minutes(wait))
          rules { index((lower(code) + "x"), name: "job_code"); index((starts + minutes(wait)), name: "job_ready") }
        }

        insert Job j { j.id = 1; j.code = "Ab"; j.starts = "2026-03-01T12:00:00Z"; j.wait = 5 }
        """;

    private const string Functions = """
        module app

        create @pure function lower(value: String): String = "upper"
        create @pure function minutes(count: Int): Int = "abs"
        create @pure function days(count: Int): Int = "abs"
        """;

    // SQLite makes the table and its indexes again for the check.
    private const string Checked = """
        module app

        alter entity Job { add check(wait > 0, name: "job_waits") }
        """;

    private const string Own = """
        module app

        alter entity Job {
          add index((wait + minutes(wait)), name: "job_own")
          add index((wait + days(wait)), name: "job_days")
          add index((starts + std.minutes(wait + 1)), name: "job_std")
        }
        """;

    // With the index and the expression themselves, which are others once either is made again.
    private const string OfPostgreSql = """
        SELECT i.indexrelid || ' ' || pg_get_indexdef(i.indexrelid) FROM pg_index i WHERE i.indrelid = 'app.job'::regclass
        UNION ALL
        SELECT d.oid || ' ' || pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d WHERE d.adrelid = 'app.job'::regclass
        UNION ALL
        SELECT slug || ' ' || (ready AT TIME ZONE 'UTC')::text FROM app.job
        ORDER BY 1
        """;

    private const string OfSqlite = """
        SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'app.job' AND sql IS NOT NULL
        UNION ALL
        SELECT slug || ' ' || ready FROM "app.job"
        ORDER BY 1
        """;

    [Test]
    public async Task What_was_made_stays_when_the_module_declares_the_name()
    {
        await using var databases = await BothAsync.CreateAsync();
        await ApplyAsync(databases, Made);
        var onPostgreSql = await databases.PostgreSql.RowsAsync(OfPostgreSql);
        var onSqlite = await databases.Sqlite.RowsAsync(OfSqlite);

        await Assert.That(onPostgreSql).Contains("ab 2026-03-01 12:05:00");
        await Assert.That(onSqlite).Contains("ab 2026-03-01 12:05:00.000000");
        await Assert.That(string.Join('\n', onPostgreSql)).Contains("job_ready");
        await Assert.That(string.Join('\n', onSqlite)).Contains("job_ready");

        foreach (var texts in new string[][] { [Made, Functions], [Made, Functions, Checked] })
        {
            await ApplyAsync(databases, texts);

            await Assert
                .That(string.Join('\n', await databases.PostgreSql.RowsAsync(OfPostgreSql)))
                .IsEqualTo(string.Join('\n', onPostgreSql));

            await Assert
                .That(string.Join('\n', await databases.Sqlite.RowsAsync(OfSqlite)))
                .IsEqualTo(string.Join('\n', onSqlite));
        }
    }

    [Test]
    public async Task What_is_made_after_it_calls_the_function_of_the_module()
    {
        await using var databases = await BothAsync.CreateAsync();
        await ApplyAsync(databases, Made, Functions, Own);
        var onPostgreSql = string.Join('\n', await databases.PostgreSql.RowsAsync(OfPostgreSql));
        var onSqlite = string.Join('\n', await databases.Sqlite.RowsAsync(OfSqlite));

        await Assert.That(onPostgreSql).Matches(@"job_own .*\(wait \+ abs\(wait\)\)");
        await Assert.That(onPostgreSql).Matches(@"job_days .*\(wait \+ abs\(wait\)\)");
        await Assert.That(onPostgreSql).Matches("job_std .*make_interval");
        await Assert.That(onSqlite).Matches("job_own.*\"abs\"\\(\"wait\"\\)");
        await Assert.That(onSqlite).Matches("job_days.*\"abs\"\\(\"wait\"\\)");
        await Assert.That(onSqlite).Matches("job_std.*goodb_add_seconds");
    }

    [Test]
    public async Task Create_leaves_what_the_body_still_says_with_std()
    {
        const string Before = """
            module app

            entity Job { id: Int @primary; starts: DateTime; wait: Int; rules { index(ends) } }

            extension Job {
              ready @stored { this.starts + minutes(this.wait) }
              ends { this.starts - minutes(this.wait) }
            }
            """;

        var after =
            Before
                .Replace(" minutes(", " std.minutes(", StringComparison.Ordinal)
                .Replace("index(ends)", "index(ends); index(own)", StringComparison.Ordinal)
            + """

                @pure function minutes(count: Int): Int = "abs"

                extension Job { own { this.wait + minutes(this.wait) } }
                """;

        using var project = new AuthoredProject();
        project.Create(Before);
        var written = project.Create(after);

        await Assert
            .That(written)
            .Contains("create @pure function minutes(count: Int): Int = \"abs\"")
            .And.Contains("add index(")
            .And.DoesNotContain("starts");

        await Assert.That(project.Create(after)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
    }

    private static Task ApplyAsync(BothAsync databases, params string[] texts) =>
        databases.ApplyAsync(Directory(texts), SqliteDirectory(texts));
}
