using System.Text.Json;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 027: a table name that came from <c>db("…")</c>.</summary>
public sealed class TableNameMigrationTests
{
    // What an earlier version wrote for the same tables: nothing says where a name came from.
    [Test]
    public async Task Marking_the_names_of_a_snapshot_is_no_change()
    {
        var diff = SchemaDiffer.Diff(Shelf(marked: false), Shelf(marked: true));

        await Assert.That(diff.IsEmpty).IsTrue();
    }

    [Test]
    public async Task A_snapshot_of_derived_names_is_written_as_before()
    {
        var derived = JsonSerializer.Serialize(Shelf(marked: false));

        await Assert.That(derived).DoesNotContain("IsNameExplicit");
        await Assert.That(JsonSerializer.Serialize(Shelf(marked: true))).Contains("IsNameExplicit");
    }

    [Test]
    public async Task Sqlite_names_a_marked_table_exactly_in_every_operation()
    {
        var created = SchemaDiffer.Diff(Fixtures.Snapshot(), Shelf(marked: true));
        var grown = SchemaDiffer.Diff(Shelf(marked: true, books: false), Shelf(marked: true));
        var dropped = SchemaDiffer.Diff(Shelf(marked: true), Fixtures.Snapshot());

        var sql =
            Sql(created, DialectId.Sqlite)
            + Sql(grown, DialectId.Sqlite)
            + Sql(dropped, DialectId.Sqlite);

        await Assert.That(sql).Contains("CREATE TABLE IF NOT EXISTS \"tbl_books\"");
        await Assert.That(sql).Contains("REFERENCES \"tbl_authors\" (\"id\")");
        await Assert.That(sql).Contains("DROP TABLE \"tbl_authors\"");
        await Assert.That(sql).DoesNotContain("shelf.");
    }

    [Test]
    public async Task Postgres_keeps_a_marked_table_in_its_schema()
    {
        var sql = Sql(
            SchemaDiffer.Diff(Fixtures.Snapshot(), Shelf(marked: true)),
            DialectId.PostgreSql
        );

        await Assert.That(sql).Contains("CREATE TABLE IF NOT EXISTS \"shelf\".\"tbl_books\"");
        await Assert.That(sql).Contains("REFERENCES \"shelf\".\"tbl_authors\" (\"id\")");
    }

    [Test]
    public async Task A_column_added_to_a_marked_table_goes_to_it_by_that_name()
    {
        var before = Shelf(marked: true);

        var after = before with
        {
            Tables =
            [
                .. before.Tables.Select(x =>
                    x with
                    {
                        Columns = [.. x.Columns, Fixtures.Col("note", "String")],
                    }
                ),
            ],
        };

        var sql = Sql(SchemaDiffer.Diff(before, after), DialectId.Sqlite);

        await Assert.That(sql).Contains("ALTER TABLE \"tbl_authors\" ADD COLUMN \"note\"");
    }

    private static string Sql(SchemaDiff diff, DialectId dialect) =>
        string.Join(
            "\n",
            MigrationDdlRenderers.For(dialect).RenderAll(diff.Operations).Select(x => x.Sql)
        );

    private static SchemaSnapshot Shelf(bool marked, bool books = true)
    {
        var author = Fixtures.Table(
            "shelf",
            "tbl_authors",
            [Fixtures.Col("id", "Int", pk: true)]
        ) with
        {
            IsNameExplicit = marked,
        };

        var reference = new ConstraintSnapshot(
            ConstraintSnapshotKind.ForeignKey,
            "tbl_books_author_id_fkey",
            ["author_id"],
            null
        )
        {
            References = new ForeignKeyTarget("shelf", "tbl_authors", "id")
            {
                IsNameExplicit = marked,
            },
        };

        var book = Fixtures.Table(
            "shelf",
            "tbl_books",
            [Fixtures.Col("id", "Int", pk: true), Fixtures.Col("author_id", "Int")],
            [reference]
        ) with
        {
            IsNameExplicit = marked,
        };

        return books ? Fixtures.Snapshot(author, book) : Fixtures.Snapshot(author);
    }
}
