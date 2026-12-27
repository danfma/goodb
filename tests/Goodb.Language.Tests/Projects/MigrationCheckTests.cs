using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Projects;

// Feature 039: one entry says of the migrations of a project what its build says.
public sealed class MigrationCheckTests
{
    private const string Folder = "/project/migrations/";

    private const string Create = """
        create module shop;

        create entity Customer {
          id: Uuid @primary;
        }
        """;

    [Test]
    public async Task Says_nothing_of_migrations_that_are_right()
    {
        var said = Said([Migration("0001_first", Create), Lock(("first", Create))]);

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Says_what_the_files_and_the_lock_show_and_what_the_replay_finds()
    {
        const string Again = "module shop;\n\ncreate entity Customer {\n  id: Uuid @primary;\n}\n";

        var said = Said([
            Migration("0001_first", Create),
            Migration("0002_again", Again),
            Lock(("first", Create), ("again", Create)),
        ]);

        await Assert.That(said).IsEqualTo("ORM235,ORM236");
    }

    [Test]
    public async Task Says_that_the_project_has_another_naming_convention()
    {
        var said = Said(
            [Migration("0001_first", Create), Lock(("first", Create))],
            NamingConvention.Verbatim
        );

        await Assert.That(said).IsEqualTo("ORM234");
    }

    [Test]
    public async Task Says_that_a_module_has_the_schema_of_the_history()
    {
        const string Taken = "create module goodb;\n\ncreate entity A {\n  id: Uuid @primary;\n}\n";

        var said = Said([Migration("0001_first", Taken), Lock(("first", Taken))]);

        await Assert.That(said).IsEqualTo("ORM236");
    }

    [Test]
    [Arguments("x: Int @range(5, 1);")]
    [Arguments("x: Date @range(\"2025-01-01\", \"2024-01-01\");")]
    public async Task Refuses_a_range_that_no_row_can_hold(string member)
    {
        var text =
            "create module shop;\n\ncreate entity Item { id: Int @primary; " + member + " }\n";

        await Assert
            .That(Said([Migration("0001_first", text), Lock(("first", text))]))
            .IsEqualTo("ORM118");
    }

    [Test]
    public async Task Reads_a_file_that_is_listed_twice_once()
    {
        var first = Migration("0001_first", Create);

        await Assert.That(Said([first, first, Lock(("first", Create))])).IsEqualTo(string.Empty);
    }

    // Read as a record, so that nothing follows from the word but that it is named (055).
    [Test]
    public async Task A_struct_of_a_migration_is_refused_and_nothing_else_is_said()
    {
        const string Written =
            "create module app;\n\ncreate entity A {\n  id: Uuid @primary;\n"
            + "  items: List<struct { name: String; }>(table: \"items\");\n}\n";

        var said = Said([Migration("0001_first", Written), Lock(("first", Written))]);

        await Assert.That(said).IsEqualTo("ORM440");
    }

    [Test]
    public async Task A_check_that_is_given_up_answers_nothing()
    {
        var given = new CancellationToken(canceled: true);

        await Assert
            .That(() =>
                MigrationCheck.Run(
                    [Migration("0001_first", Create), Lock(("first", Create))],
                    SettingsWith(NamingConvention.SnakeCase),
                    given
                )
            )
            .Throws<OperationCanceledException>();
    }

    private static string Said(
        IReadOnlyList<MigrationDirectoryFile> files,
        NamingConvention naming = NamingConvention.SnakeCase
    ) =>
        string.Join(
            ",",
            MigrationCheck.Run(files, SettingsWith(naming)).Select(x => x.Descriptor.Id).Order()
        );

    private static ProjectSettings SettingsWith(NamingConvention naming) =>
        new("Project", "/project", naming, default);

    private static MigrationDirectoryFile Migration(string label, string text) =>
        new(Folder + label + MigrationFileName.Extension, text);

    private static MigrationDirectoryFile Lock(params (string Name, string Text)[] entries) =>
        new(
            Folder + MigrationLock.FileName,
            "goodb-migrations 1 naming=snake_case\n"
                + string.Concat(
                    entries.Select(x => $"{x.Name} {MigrationHash.Of(x.Text).Value} 1\n")
                )
        );
}
