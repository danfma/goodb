using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 024: how foreign keys are diffed and rendered.</summary>
public sealed class ForeignKeyMigrationTests
{
    private const string Unsupported = "unsupported";

    private static readonly string[] TeamDrops =
    [
        "DROP TABLE \"lib_player\"",
        "DROP TABLE \"lib_team\"",
    ];

    [Test]
    public async Task A_foreign_key_the_last_snapshot_does_not_have_is_an_addition()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Library(foreignKeys: false), Fixtures.Library());

        await Assert.That(diff.IsDestructive).IsFalse();
        await Assert.That(diff.Unsupported).IsEmpty();

        await Assert
            .That(Sql(diff, DialectId.PostgreSql))
            .IsEquivalentTo(
                new[]
                {
                    "ALTER TABLE \"lib\".\"book\" ADD CONSTRAINT \"book_author_id_fkey\" "
                        + "FOREIGN KEY (\"author_id\") REFERENCES \"lib\".\"author\" (\"id\")",
                }
            );
    }

    [Test]
    public async Task An_unchanged_foreign_key_is_no_change()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Library(), Fixtures.Library());

        await Assert.That(diff.IsEmpty).IsTrue();
    }

    [Test]
    public async Task A_foreign_key_that_goes_away_is_dropped_before_its_column()
    {
        var without = Fixtures.Snapshot(
            Fixtures.Table("lib", "author", [Fixtures.Col("id", "Int", pk: true)]),
            Fixtures.Table("lib", "book", [Fixtures.Col("id", "Int", pk: true)])
        );

        var diff = SchemaDiffer.Diff(Fixtures.Library(), without);

        await Assert
            .That(diff.Operations.Select(x => x.GetType()))
            .IsEquivalentTo(
                new[] { typeof(DropConstraintOperation), typeof(DropColumnOperation) },
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    public async Task Tables_that_refer_to_each_other_lose_their_foreign_keys_before_either_is_dropped()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Teams(), Fixtures.Snapshot());

        await Assert
            .That(diff.Operations.Select(x => x.GetType()))
            .IsEquivalentTo(
                new[]
                {
                    typeof(DropConstraintOperation),
                    typeof(DropConstraintOperation),
                    typeof(DropTableOperation),
                    typeof(DropTableOperation),
                },
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    public async Task Postgres_adds_the_foreign_keys_of_new_tables_after_all_of_them()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Snapshot(), Fixtures.Teams());

        var sql = Sql(diff, DialectId.PostgreSql);

        await Assert.That(sql.Count).IsEqualTo(5);
        await Assert.That(sql.Take(3).Any(x => x.Contains("FOREIGN KEY"))).IsFalse();
        await Assert.That(sql[3]).Contains("ADD CONSTRAINT \"player_team_id_fkey\" FOREIGN KEY");
        await Assert.That(sql[4]).Contains("ADD CONSTRAINT \"team_captain_id_fkey\" FOREIGN KEY");
    }

    [Test]
    public async Task Sqlite_declares_the_foreign_keys_of_a_new_table_in_it()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Snapshot(), Fixtures.Library());

        var sql = Sql(diff, DialectId.Sqlite);

        await Assert
            .That(sql[2])
            .IsEqualTo(
                "CREATE TABLE IF NOT EXISTS \"lib_book\" (\"id\" INTEGER NOT NULL PRIMARY KEY, "
                    + "\"author_id\" INTEGER NOT NULL, CONSTRAINT \"book_author_id_fkey\" "
                    + "FOREIGN KEY (\"author_id\") REFERENCES \"lib_author\" (\"id\"))"
            );
    }

    [Test]
    public async Task Sqlite_cannot_add_a_foreign_key_to_a_table_that_exists()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Library(foreignKeys: false), Fixtures.Library());

        await Assert.That(Sql(diff, DialectId.Sqlite)).IsEquivalentTo(new[] { Unsupported });
    }

    // Dropping the table drops its constraints, so there is nothing SQLite cannot do.
    [Test]
    public async Task Sqlite_drops_a_table_with_a_foreign_key()
    {
        var diff = SchemaDiffer.Diff(Fixtures.Teams(), Fixtures.Snapshot());

        await Assert.That(Sql(diff, DialectId.Sqlite)).IsEquivalentTo(TeamDrops);
    }

    private static List<string> Sql(SchemaDiff diff, DialectId dialect) =>
        [
            .. MigrationDdlRenderers
                .For(dialect)
                .RenderAll(diff.Operations)
                .Select(x => x.Sql ?? Unsupported),
        ];
}
