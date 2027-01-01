using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A check in SQL that is written in the language with the same rule (112): the example of the guide of migrations, which
/// declares the change and runs nothing.
/// </summary>
public sealed class CheckLeavesSqlMigrationConformanceTests
{
    private const string InSql = """
        module moved

        entity Item {
          id: Int @primary
          low: Int
          high: Int

          rules {
            check("low < high", language: "sql", name: "item_range")
          }
        }
        """;

    private const string Declared = """
        module moved

        declare {
          alter entity Item {
            remove check(name: "item_range")
            add check(low < high, name: "item_range")
          }
        } run {}
        """;

    private const string Constraint =
        "SELECT oid::text, xmin::text FROM pg_constraint WHERE conname = 'item_range'";

    private static readonly string InTheLanguage = InSql.Replace(
        "check(\"low < high\", language: \"sql\"",
        "check(low < high"
    );

    [Test]
    public async Task What_create_writes_makes_the_constraint_again()
    {
        using var project = new AuthoredProject();
        project.Create(InSql);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        var before = await databases.PostgreSql.RowsAsync(Constraint);

        var written = project.Create(InTheLanguage);

        await Assert.That(written).Contains("remove check(name: \"item_range\")");
        await Assert.That(written).Contains("add check(low < high, name: \"item_range\")");

        await databases.ApplyAsync(project);
        var after = await databases.PostgreSql.RowsAsync(Constraint);

        await Assert.That(after).HasSingleItem().And.IsNotEquivalentTo(before);
    }

    [Test]
    public async Task What_is_declared_runs_nothing_and_goes_on()
    {
        using var project = new AuthoredProject();
        project.Create(InSql);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 1, 5)");
        var before = await databases.PostgreSql.RowsAsync(Constraint);
        var tableBefore = await databases.Sqlite.TableSqlAsync("moved.item");

        project.Create(InTheLanguage);
        project.Rewrite(Declared);

        await Assert.That(project.Create(InTheLanguage)).IsEqualTo(string.Empty);

        await databases.ApplyAsync(project);

        await Assert.That(await databases.PostgreSql.RowsAsync(Constraint)).IsEquivalentTo(before);

        await Assert
            .That(await databases.Sqlite.TableSqlAsync("moved.item"))
            .IsEqualTo(tableBefore);

        await databases.RefusesAsync("item_range", "INSERT INTO ITEM VALUES (2, 5, 0)");

        // SQLite adds a unique member by building the table again, and holds it to what is declared.
        project.Create(InTheLanguage.Replace("high: Int", "high: Int @unique"));
        await databases.ApplyAsync(project);

        await databases.RefusesAsync("item_range", "INSERT INTO ITEM VALUES (3, 5, 0)");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (4, 1, 6)");
    }

    // SQLite compares the text that the table has with the declared one, when it has to build the table again.
    [Test]
    public async Task The_same_rule_in_other_words_stops_what_builds_the_table_of_SQLite_again()
    {
        using var project = new AuthoredProject();
        project.Create(InSql.Replace("low < high", "high > low"));
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        project.Create(InTheLanguage);
        project.Rewrite(Declared);
        await databases.ApplyAsync(project);

        project.Create(InTheLanguage.Replace("high: Int", "high: Int @unique"));
        var (postgreSql, sqlite) = await databases.TryApplyAsync(project);

        await Assert.That(postgreSql.Refusal).IsNull();

        await Assert
            .That(sqlite.Refusal?.Message)
            .Contains("has a constraint that no migration declares");

        await databases.RefusesAsync("item_range", "INSERT INTO ITEM VALUES (3, 5, 0)");
    }

    [Test]
    public async Task One_that_a_sql_block_made_is_added_without_a_remove()
    {
        using var project = new AuthoredProject();

        project.Create(
            """
            module moved

            entity Item {
              id: Int @primary
              low: Int
              high: Int
            }
            """
        );

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        await databases.PostgreSql.ExecuteAsync(
            "ALTER TABLE moved.item ADD CONSTRAINT item_range CHECK (low < high)"
        );

        var before = await databases.PostgreSql.RowsAsync(Constraint);

        project.Create(InTheLanguage);
        project.Rewrite(Declared.Replace("remove check(name: \"item_range\")", ""));

        var report = await databases.TryApplyAsync(project);

        await Assert.That(report.PostgreSql.Refusal).IsNull();

        await Assert.That(await databases.PostgreSql.RowsAsync(Constraint)).IsEquivalentTo(before);

        await Assert.That(project.Create(InTheLanguage)).IsEqualTo(string.Empty);
    }
}
