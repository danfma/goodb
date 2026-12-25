using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>
/// A column that passes from one member to another keeps its data, which would then be read as something else: a change
/// that needs a person.
/// </summary>
public sealed class ReusedColumnDiffTests
{
    [Test]
    public async Task Two_members_that_exchange_their_columns_are_both_reported()
    {
        var before = Article(Held("first", "writer"), Held("second", "editor"));
        var after = Article(Held("second", "writer"), Held("first", "editor"));

        var diff = SchemaDiffer.Diff(before, after);

        await Assert.That(diff.Operations).IsEmpty();
        await Assert.That(diff.Unsupported.Count).IsEqualTo(2);
        var reports = diff.Unsupported.Select(x => x.Description).Order().ToList();
        await Assert.That(reports[0]).Contains("'article.first'");
        await Assert.That(reports[0]).Contains("member 'writer'");
        await Assert.That(reports[0]).Contains("member 'editor'");
        await Assert.That(reports[1]).Contains("'article.second'");
    }

    [Test]
    public async Task A_member_that_takes_the_column_of_one_that_left_is_reported()
    {
        var before = Article(Held("first", "writer"), Held("second", "editor"));
        var after = Article(Held("second", "writer"));

        var diff = SchemaDiffer.Diff(before, after);

        var report = diff.Unsupported.Single().Description;
        await Assert.That(report).Contains("'article.second'");
        await Assert.That(report).Contains("member 'editor'");
        await Assert.That(report).Contains("member 'writer'");
        await Assert.That(diff.Operations.Single()).IsTypeOf<DropColumnOperation>();
    }

    // @column keeps the column of a renamed member, whose new name no column held.
    [Test]
    public async Task A_member_renamed_with_the_column_it_had_is_not_reported()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("title", "title")),
            Article(Held("title", "headline"))
        );

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    // Also what a rename looks like when it wrote no migration and the earlier name is then given to a new member.
    [Test]
    public async Task A_new_member_under_the_column_of_one_that_moved_is_reported()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("title", "title")),
            Article(Held("title", "headline"), Held("full_title", "title"))
        );

        await Assert.That(diff.Unsupported.Single().Description).Contains("member 'headline'");
        await Assert.That(diff.Operations.Single()).IsTypeOf<AddColumnOperation>();
    }

    // What the guide says is not seen: both were renamed before, which wrote no migration.
    [Test]
    public async Task Two_renamed_members_that_exchange_their_columns_are_not_seen()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("first", "writer"), Held("second", "editor")),
            Article(Held("first", "reviewer"), Held("second", "author"))
        );

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    [Test]
    public async Task A_member_that_moves_to_a_new_column_is_not_reported()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("first", "writer")),
            Article(Held("author", "writer"))
        );

        await Assert.That(diff.Unsupported).IsEmpty();
        await Assert.That(diff.Operations.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Members_written_in_another_order_change_nothing()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("first", "writer"), Held("second", "editor")),
            Article(Held("second", "editor"), Held("first", "writer"))
        );

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    [Test]
    [Arguments(null, "editor")]
    [Arguments("writer", null)]
    public async Task A_snapshot_without_members_says_nothing_about_them(
        string? before,
        string? after
    )
    {
        var diff = SchemaDiffer.Diff(Article(Held("first", before)), Article(Held("first", after)));

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    [Test]
    public async Task A_column_that_changes_its_type_and_its_member_says_both()
    {
        var diff = SchemaDiffer.Diff(
            Article(Held("first", "writer")),
            Article(Held("first", "editor") with { DslType = "String" }, Held("author", "writer"))
        );

        await Assert.That(diff.Unsupported.Count).IsEqualTo(2);
    }

    // A migration written before members were recorded has to keep its content hash.
    [Test]
    public async Task A_member_is_written_in_an_artifact_only_where_it_is_known()
    {
        var dir = Directory.CreateTempSubdirectory("goodb_members_").FullName;

        try
        {
            var first = MigrationRunner.Create(Article(Held("first", null)), dir, "init");

            var second = MigrationRunner.Create(
                Article(Held("first", "writer"), Held("second", "editor")),
                dir,
                "editor"
            );

            var third = MigrationRunner.Create(Article(Held("first", "writer")), dir, "no_editor");

            await Assert.That(await File.ReadAllTextAsync(first.Path!)).DoesNotContain("Member");
            await Assert.That(await File.ReadAllTextAsync(second.Path!)).Contains("\"editor\"");
            // The chain is read back and its hashes are checked before anything is added to it.
            await Assert.That(third.Refusal).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Two_entities_that_exchange_their_tables_are_both_reported()
    {
        var before = Tables(Of("first", "desk.Inbox"), Of("second", "desk.Archive"));
        var after = Tables(Of("second", "desk.Inbox"), Of("first", "desk.Archive"));

        var diff = SchemaDiffer.Diff(before, after);

        await Assert.That(diff.Operations).IsEmpty();
        var reports = diff.Unsupported.Select(x => x.Description).Order().ToList();
        await Assert.That(reports.Count).IsEqualTo(2);
        await Assert.That(reports[0]).Contains("Table 'first' held entity 'desk.Inbox'");
        await Assert.That(reports[0]).Contains("now holds entity 'desk.Archive'");
        await Assert.That(reports[1]).Contains("Table 'second'");
    }

    [Test]
    public async Task An_entity_that_moves_to_the_table_of_one_that_left_is_reported()
    {
        var before = Tables(Of("first", "desk.Inbox"), Of("second", "desk.Archive"));
        var after = Tables(Of("second", "desk.Inbox"));

        var diff = SchemaDiffer.Diff(before, after);

        await Assert.That(diff.Unsupported.Single().Description).Contains("Table 'second'");
        await Assert.That(diff.Operations.Single()).IsTypeOf<DropTableOperation>();
    }

    // @table keeps the table of a renamed entity, whose new name no table had.
    [Test]
    public async Task An_entity_renamed_with_the_table_it_had_is_not_reported()
    {
        var diff = SchemaDiffer.Diff(
            Tables(Of("first", "desk.Inbox")),
            Tables(Of("first", "desk.Incoming"))
        );

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    [Test]
    public async Task A_new_entity_under_the_table_of_one_that_moved_is_reported()
    {
        var diff = SchemaDiffer.Diff(
            Tables(Of("first", "desk.Inbox")),
            Tables(Of("first", "desk.Incoming"), Of("second", "desk.Inbox"))
        );

        await Assert.That(diff.Unsupported.Single().Description).Contains("Table 'first'");
        await Assert.That(diff.Operations.Single()).IsTypeOf<CreateTableOperation>();
    }

    [Test]
    [Arguments(null, "desk.Archive")]
    [Arguments("desk.Inbox", null)]
    public async Task A_snapshot_without_entities_says_nothing_about_them(
        string? before,
        string? after
    )
    {
        var diff = SchemaDiffer.Diff(
            Tables(Of("first", before), Of("second", "desk.Archive")),
            Tables(Of("first", after), Of("second", "desk.Archive"))
        );

        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.Unsupported).IsEmpty();
    }

    // A migration written before entities were recorded has to keep its content hash.
    [Test]
    public async Task An_entity_is_written_in_an_artifact_only_where_it_is_known()
    {
        var dir = Directory.CreateTempSubdirectory("goodb_entities_").FullName;

        try
        {
            var first = MigrationRunner.Create(Tables(Of("first", null)), dir, "init");

            var second = MigrationRunner.Create(
                Tables(Of("first", "desk.Inbox"), Of("second", "desk.Archive")),
                dir,
                "archive"
            );

            var third = MigrationRunner.Create(
                Tables(Of("first", "desk.Inbox")),
                dir,
                "no_archive"
            );

            await Assert.That(await File.ReadAllTextAsync(first.Path!)).DoesNotContain("Entity");
            await Assert.That(await File.ReadAllTextAsync(second.Path!)).Contains("desk.Archive");
            await Assert.That(third.Refusal).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static TableSnapshot Of(string table, string? entity) =>
        Fixtures.Table("desk", table, [Fixtures.Col("id", "Int", pk: true)]) with
        {
            Entity = entity,
        };

    private static SchemaSnapshot Tables(params TableSnapshot[] tables) =>
        Fixtures.Snapshot(tables);

    private static ColumnSnapshot Held(string column, string? member) =>
        Fixtures.Col(column, "Int") with
        {
            Member = member,
        };

    private static SchemaSnapshot Article(params ColumnSnapshot[] columns) =>
        Fixtures.Snapshot(
            Fixtures.Table("desk", "article", [Fixtures.Col("id", "Int", pk: true), .. columns])
        );
}
