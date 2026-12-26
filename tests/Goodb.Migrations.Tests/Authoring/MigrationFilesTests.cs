using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Migrations.Files;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What 'create' leaves on disk (specs/031, "Files, numbers, lock").
public class MigrationFilesTests
{
    private const string First = "module m; entity Item { id: Int @primary; }";

    private const string Second = "module m; entity Item { id: Int @primary; note: String?; }";

    [Test]
    public async Task The_first_migration_is_0001_and_brings_the_lock_with_its_header()
    {
        using var directory = new TemporaryDirectory();

        var result = Create(directory, First, "create_shop");

        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(Path.GetFileName(result.Written)).IsEqualTo("0001_create_shop.goml");

        await Assert
            .That(directory.Names)
            .IsEquivalentTo(["0001_create_shop.goml", "migrations.lock"]);

        var hash = MigrationHash.Of(directory.Text("0001_create_shop.goml")).Value;

        await Assert
            .That(directory.Text("migrations.lock"))
            .IsEqualTo($"goodb-migrations 1 naming=snake_case\ncreate_shop {hash} 1\n");
    }

    [Test]
    public async Task The_next_migration_takes_the_next_number_and_one_more_line()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "create_shop");
        var before = directory.Text("migrations.lock");

        var result = Create(directory, Second);

        await Assert.That(Path.GetFileName(result.Written)).IsEqualTo("0002_migration_0002.goml");

        var hash = MigrationHash.Of(directory.Text("0002_migration_0002.goml")).Value;

        await Assert
            .That(directory.Text("migrations.lock"))
            .IsEqualTo($"{before}migration_0002 {hash} 1\n");
    }

    [Test]
    public async Task A_lock_with_the_line_ends_of_Windows_keeps_them()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        directory.Put("migrations.lock", directory.Text("migrations.lock").Replace("\n", "\r\n"));

        Create(directory, Second, "two");

        var written = directory.Text("migrations.lock");
        await Assert.That(written.Split("\r\n").Length).IsEqualTo(4);
        await Assert.That(written.Replace("\r\n", "")).DoesNotContain("\n");
    }

    [Test]
    public async Task What_is_left_to_a_person_is_told_with_its_line_and_the_entity()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");

        var result = Create(
            directory,
            "module m; entity Item { id: Int @primary; code: String; }",
            "two"
        );

        await Assert.That(result.HasErrors).IsFalse();
        await Assert.That(result.Written).IsNotNull();
        await Assert.That(result.Undecided.Select(x => x.Descriptor.Id)).IsEquivalentTo(["ORM237"]);
        await Assert.That(result.Undecided[0].Location!.FilePath).EndsWith("0002_two.goml");
    }

    [Test]
    public async Task What_could_not_be_written_is_named()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, "module m; entity Item { id: Int @primary; a: String @column(\"x\"); }");

        var result = Create(
            directory,
            "module m; entity Item { id: Int @primary; b: String @column(\"x\"); }"
        );

        await Assert.That(result.Unwritten).Contains("m.Item");
    }

    [Test]
    public async Task Nothing_to_write_writes_nothing()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First);
        var before = directory.Names;

        var result = Create(directory, First);

        await Assert.That(result.Written).IsNull();
        await Assert.That(result.HasErrors).IsFalse();
        await Assert.That(directory.Names).IsEquivalentTo(before);
    }

    [Test]
    [Arguments("Add-Phone")]
    [Arguments("")]
    [Arguments("../escape")]
    [Arguments("create_shop")]
    public async Task A_name_that_is_none_or_is_taken_is_ORM233_and_writes_nothing(string name)
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "create_shop");

        var result = Create(directory, Second, name);

        await Assert.That(result.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM233");
        await Assert.That(directory.Names.Length).IsEqualTo(2);
    }

    [Test]
    public async Task A_directory_whose_replay_has_errors_gets_nothing_and_they_are_told()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        directory.Put("0002_two.goml", "module m; keep entity Nothing;");
        Lock(directory, "one", "two");

        var result = Create(directory, Second);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM236");
        await Assert.That(directory.Names.Length).IsEqualTo(3);
    }

    [Test]
    public async Task A_todo_that_is_left_keeps_the_next_migration_from_being_written()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        Create(directory, First.Replace("}", "note: String; }"), "two");

        var result = Create(directory, Second);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM237");
        await Assert.That(directory.Names.Length).IsEqualTo(3);
    }

    [Test]
    public async Task A_lock_that_disagrees_with_the_directory_is_ORM234()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        directory.Put("0002_two.goml", "");

        var result = Create(directory, Second);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM234");
        await Assert.That(directory.Names.Length).IsEqualTo(3);
    }

    [Test]
    public async Task A_project_of_another_naming_convention_than_the_lock_is_ORM234()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");

        var result = new MigrationAuthor(new AuthoredDirectory(directory.Migrations)).Create(
            new MigrationRequest([new SchemaSource("schema/a.goql", Second, "verbatim")])
        );

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM234");
        await Assert.That(directory.Names.Length).IsEqualTo(2);
    }

    [Test]
    public async Task A_naming_convention_that_is_none_is_told_by_its_name()
    {
        using var directory = new TemporaryDirectory();
        var author = new MigrationAuthor(new AuthoredDirectory(directory.Migrations));

        var result = author.Create(
            new MigrationRequest([new SchemaSource("schema/a.goql", Second, "kebab")])
        );

        await Assert.That(result.Diagnostics.Single().Message).Contains("'kebab' is not");
        await Assert.That(result.Written).IsNull();
    }

    [Test]
    public async Task A_newer_language_is_refused()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        directory.Put("migrations.lock", directory.Text("migrations.lock").Replace(" 1\n", " 2\n"));

        var result = Create(directory, Second);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM248");
        await Assert.That(directory.Names.Length).IsEqualTo(2);
    }

    [Test]
    public async Task A_stale_hash_is_told_and_the_line_stays_as_it_was()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");
        var line = directory.Text("migrations.lock");
        directory.Put("0001_one.goml", directory.Text("0001_one.goml") + "# read\n");

        var result = Create(directory, Second, "two");

        await Assert.That(result.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM235");
        await Assert.That(result.Written).IsNotNull();
        await Assert.That(directory.Text("migrations.lock")).StartsWith(line);
    }

    [Test]
    public async Task A_schema_with_errors_gives_them_and_nothing_is_written()
    {
        using var directory = new TemporaryDirectory();

        var result = Create(directory, "module m; entity Item { owner: Nobody; }");

        await Assert.That(result.HasErrors).IsTrue();
        await Assert.That(directory.Names.Length).IsEqualTo(0);
    }

    [Test]
    public async Task A_schema_without_a_module_is_refused_by_the_rules_of_a_schema()
    {
        using var directory = new TemporaryDirectory();

        var result = Create(directory, "entity Item { id: Int @primary; }");

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM095");
        await Assert.That(directory.Names.Length).IsEqualTo(0);
    }

    [Test]
    public async Task An_empty_migration_holds_the_module_line_alone()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, First, "one");

        var result = new MigrationAuthor(new AuthoredDirectory(directory.Migrations)).Create(
            new MigrationRequest(Sources(Second), "by_hand", IsEmpty: true)
        );

        await Assert.That(result.HasErrors).IsFalse();
        await Assert.That(directory.Text("0002_by_hand.goml")).IsEqualTo("module m;\n");
    }

    [Test]
    public async Task An_empty_first_migration_is_an_empty_file_that_the_next_create_follows()
    {
        using var directory = new TemporaryDirectory();
        var author = new MigrationAuthor(new AuthoredDirectory(directory.Migrations));

        author.Create(new MigrationRequest(Sources(First), "by_hand", IsEmpty: true));
        var result = author.Create(new MigrationRequest(Sources(First), "shop"));

        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(Path.GetFileName(result.Written)).IsEqualTo("0002_shop.goml");
    }

    [Test]
    public async Task A_file_that_is_there_is_never_overwritten()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", "kept");

        await Assert
            .That(() =>
                new AuthoredDirectory(directory.Migrations).Add(
                    MigrationFileName.From("0001_one.goml")!.Value,
                    "other",
                    "lock"
                )
            )
            .Throws<IOException>();

        await Assert.That(directory.Text("0001_one.goml")).IsEqualTo("kept");
        await Assert.That(directory.Names).IsEquivalentTo(["0001_one.goml"]);
    }

    // The lock cannot be replaced by a file when a directory has its name.
    [Test]
    public async Task A_migration_whose_lock_cannot_be_written_is_taken_away_again()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Migrations, "migrations.lock"));

        await Assert
            .That(() =>
                new AuthoredDirectory(directory.Migrations).Add(
                    MigrationFileName.From("0001_one.goml")!.Value,
                    "text",
                    "lock"
                )
            )
            .Throws<System.Exception>();

        await Assert.That(directory.Names.Length).IsEqualTo(0);
    }

    // The history of migrations has that database schema to itself, which the build says of the migrations too.
    [Test]
    public async Task A_module_in_the_schema_of_the_history_is_refused_and_nothing_is_written()
    {
        using var directory = new TemporaryDirectory();

        var result = Create(
            directory,
            "module m @schema(\"goodb\"); entity Item { id: Int @primary; }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM236");
        await Assert.That(directory.Names.Length).IsEqualTo(0);
    }

    [Test]
    public async Task A_table_in_the_schema_of_the_history_is_refused_in_a_file_that_leaves_a_todo()
    {
        using var directory = new TemporaryDirectory();
        Create(directory, "module m; entity Item { id: Int @primary; note: String; }", "one");

        var result = Create(
            directory,
            "module m; entity Item { id: Int @primary; note: Int; }"
                + " @table(\"log\", schema: \"goodb\") entity Log { id: Int @primary; }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM236");
        await Assert.That(result.Written).IsNull();
        await Assert.That(directory.Names.Length).IsEqualTo(2);
    }

    private static AuthoringResult Create(
        TemporaryDirectory directory,
        string schema,
        string? name = null
    ) =>
        new MigrationAuthor(new AuthoredDirectory(directory.Migrations)).Create(
            new MigrationRequest(Sources(schema), name)
        );

    // A lock written by hand, which lists those files as they are.
    private static void Lock(TemporaryDirectory directory, params string[] names) =>
        directory.Put(
            "migrations.lock",
            "goodb-migrations 1 naming=snake_case\n"
                + string.Concat(
                    names.Select(
                        (x, i) =>
                            $"{x} {MigrationHash.Of(directory.Text($"{i + 1:D4}_{x}.goml")).Value} 1\n"
                    )
                )
        );
}
