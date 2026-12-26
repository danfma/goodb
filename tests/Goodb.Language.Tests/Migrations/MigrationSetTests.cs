using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

// What the names and the numbers of the files, and the lock, show without reading a statement.
public sealed class MigrationSetTests
{
    private const string Folder = "/project/migrations/";
    private const string Header = "goodb-migrations 1 naming=snake_case\n";

    [Test]
    public async Task Gives_the_files_in_the_order_of_their_numbers()
    {
        var set = Read(
            Locked("create_shop", "add_email", "tidy"),
            "10000_tidy",
            "0002_add_email",
            "0001_create_shop"
        );

        // The numbers of this example have a gap on purpose: the order is by number, not by text.
        await Assert
            .That(string.Join(",", set.Files.Select(x => x.FileName.Name)))
            .IsEqualTo("create_shop,add_email,tidy");
    }

    [Test]
    public async Task Says_nothing_of_a_directory_that_is_in_order()
    {
        var set = Read(Locked("create_shop", "add_email"), "0001_create_shop", "00002_add_email");

        await Assert.That(Said(set)).IsEqualTo(string.Empty);
        await Assert.That(set.Replayable!.Files.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Says_nothing_where_there_is_no_migration()
    {
        await Assert.That(Said(Read(lockText: null))).IsEqualTo(string.Empty);
        await Assert.That(Said(Read(Header))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Refuses_two_files_with_one_number()
    {
        var set = Read(
            Locked("create_shop", "add_email", "add_phone"),
            "0001_create_shop",
            "0002_add_phone",
            "0002_add_email"
        );

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM231 0002_add_phone.goml(1,1): 0002_add_email and 0002_add_phone both have number 2. "
                    + "Run 'goodb migration rebase'."
            );
    }

    [Test]
    public async Task Refuses_a_gap()
    {
        var set = Read(Locked("add_email", "tidy"), "0002_add_email", "0004_tidy");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                """
                ORM232 0002_add_email.goml(1,1): There is no migration 1: 0002_add_email is the first.
                ORM232 0004_tidy.goml(1,1): There is no migration 3: 0002_add_email is followed by 0004_tidy.
                """
            );
    }

    [Test]
    public async Task Refuses_a_name_that_appears_twice()
    {
        var set = Read(Locked("add_phone", "add_phone"), "0001_add_phone", "0002_add_phone");

        await Assert
            .That(Said(set))
            .Contains(
                "ORM233 0002_add_phone.goml(1,1): 0001_add_phone and 0002_add_phone have one name. "
                    + "Rename the one that is not applied."
            );
    }

    // A file that was left out would be a migration that silently never runs.
    [Test]
    [Arguments("add_email")]
    [Arguments("001_add_email")]
    [Arguments("0001-add_email")]
    [Arguments("0001_")]
    [Arguments("0001_Add_Email")]
    [Arguments("0001_add email")]
    [Arguments("0000_add_email")]
    [Arguments("99999999999_add_email")]
    [Arguments("0001_añadir")]
    public async Task Refuses_a_file_with_another_form_of_name(string name)
    {
        var set = Read(Header, name);

        await Assert.That(set.Replayable).IsNull();

        await Assert
            .That(Said(set))
            .IsEqualTo(
                $"ORM234 {name}.goml(1,1): '{name}.goml' is not the name of a migration, which is its number in at least "
                    + "four digits, '_' and a name of a-z, 0-9 and '_', such as 0001_create_shop.goml."
            );
    }

    // It would be read by nothing: the migration would silently never run.
    [Test]
    public async Task Tells_a_file_with_the_former_extension_its_new_name()
    {
        var set = MigrationSet.Read([
            new MigrationDirectoryFile(Folder + "0001_tidy.goqm", "text of tidy\n"),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("tidy")),
        ]);

        await Assert.That(set.Replayable).IsNull();

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 0001_tidy.goqm(1,1): '0001_tidy.goqm' is not the name of a migration, which ends in "
                    + "'.goml'. Rename it to 0001_tidy.goml."
            );
    }

    [Test]
    public async Task Says_nothing_of_a_gap_that_a_file_with_another_form_of_name_may_fill()
    {
        var set = Read(Header, "0001_CreateShop", "0002_tidy");

        await Assert.That(set.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(Said(set)).StartsWith("ORM234 0001_CreateShop.goml");
    }

    [Test]
    public async Task Refuses_two_files_with_one_number_beside_one_with_another_form_of_name()
    {
        var set = Read(Header, "0001_shop", "0001_tidy", "junk");

        await Assert
            .That(string.Join(",", set.Diagnostics.Select(x => x.Descriptor.Id)))
            .IsEqualTo("ORM234,ORM231");
    }

    [Test]
    public async Task Refuses_migrations_without_a_lock()
    {
        var set = Read(lockText: null, "0001_create_shop");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 0001_create_shop.goml(1,1): There is no migrations.lock beside the migrations. "
                    + "Restore the file from version control."
            );
    }

    [Test]
    public async Task Refuses_a_second_lock()
    {
        var set = MigrationSet.Read([
            Source("0001_create_shop"),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("create_shop")),
            new MigrationDirectoryFile("/other/migrations.lock", Header),
        ]);

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(1,1): There is more than one migrations.lock: a project has one directory of "
                    + "migrations."
            );
    }

    [Test]
    public async Task Refuses_a_file_that_the_lock_does_not_list()
    {
        var set = Read(Locked("create_shop"), "0001_create_shop", "0002_tidy");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(3,1): migrations.lock does not list 0002_tidy. "
                    + "Run 'goodb migration lock' to add it."
            );
    }

    [Test]
    public async Task Refuses_a_file_before_one_that_the_lock_lists()
    {
        var set = Read(Locked("tidy"), "0001_create_shop", "0002_tidy");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(3,1): migrations.lock does not list 0001_create_shop. "
                    + "Run 'goodb migration rebase'."
            );
    }

    [Test]
    public async Task Refuses_a_line_without_a_file()
    {
        var set = Read(Locked("create_shop", "tidy"), "0001_create_shop");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(3,1): migrations.lock lists 'tidy', which no file has. "
                    + "Run 'goodb migration rebase'."
            );
    }

    [Test]
    public async Task Refuses_another_order()
    {
        var set = Read(
            Locked("create_shop", "tidy", "add_email"),
            "0001_create_shop",
            "0002_add_email",
            "0003_tidy"
        );

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(3,1): migrations.lock lists 'tidy' where 0002_add_email is. "
                    + "Run 'goodb migration rebase'."
            );
    }

    [Test]
    public async Task Refuses_another_naming_convention_than_that_of_the_project()
    {
        var set = Read(Locked("create_shop"), "0001_create_shop");

        await Assert.That(set.ConventionProblem(NamingConvention.SnakeCase)).IsNull();

        await Assert
            .That(set.ConventionProblem(NamingConvention.Verbatim)!.Message)
            .IsEqualTo(
                "The migrations were written under the naming convention snake_case and the project has verbatim. "
                    + "A project with migrations cannot change its GoodbNamingConvention."
            );
    }

    // `goodb migration create` may be the first to write under a convention.
    [Test]
    public async Task Leaves_a_lock_without_a_migration_to_any_naming_convention()
    {
        await Assert.That(Read(Header).ConventionProblem(NamingConvention.Verbatim)).IsNull();

        await Assert
            .That(Read(lockText: null).ConventionProblem(NamingConvention.Verbatim))
            .IsNull();
    }

    // What the files mean is not known then, and a replay would add errors that are none.
    [Test]
    [Arguments(null)]
    [Arguments("unreadable")]
    [Arguments("goodb-migrations 2 naming=snake_case")]
    public async Task Gives_nothing_to_replay_without_a_lock_that_reads(string? lockText)
    {
        var set = Read(lockText, "0001_create_shop");

        await Assert.That(set.Replayable).IsNull();
        await Assert.That(set.Diagnostics.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Gives_a_migration_that_the_lock_does_not_list_to_a_replay()
    {
        var set = Read(Locked("create_shop"), "0001_create_shop", "0002_tidy");

        await Assert.That(set.Replayable!.Files.Count).IsEqualTo(2);
        await Assert.That(set.Replayable.Convention).IsEqualTo(NamingConvention.SnakeCase);
    }

    [Test]
    public async Task Takes_a_path_that_is_given_twice_for_one_file()
    {
        var set = MigrationSet.Read([
            Source("0001_tidy"),
            Source("0001_tidy"),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("tidy")),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("tidy")),
            new MigrationDirectoryFile(Folder + "README.md", "not looked at"),
        ]);

        await Assert.That(Said(set)).IsEqualTo(string.Empty);
        await Assert.That(set.Files.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Warns_of_a_hash_that_is_stale()
    {
        var set = MigrationSet.Read([
            Source("0001_create_shop"),
            new MigrationDirectoryFile(Folder + "0002_tidy.goml", "edited"),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("create_shop", "tidy")),
        ]);

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM235 migrations.lock(3,1): 0002_tidy changed since its line was written. Run 'goodb migration lock'."
            );

        await Assert
            .That(set.Diagnostics[0].Descriptor.DefaultSeverity.ToString())
            .IsEqualTo("Warning");
    }

    [Test]
    public async Task Takes_a_checkout_with_other_line_ends_for_the_same_file()
    {
        var set = MigrationSet.Read([
            new MigrationDirectoryFile(Folder + "0001_tidy.goml", "\uFEFFtext of tidy\r\n"),
            new MigrationDirectoryFile(Folder + "migrations.lock", Locked("tidy")),
        ]);

        await Assert.That(Said(set)).IsEqualTo(string.Empty);
    }

    // The order of the lines cannot be judged while the numbers of the files do not say one.
    [Test]
    public async Task Leaves_the_lines_of_the_lock_alone_while_the_numbers_are_wrong()
    {
        var set = Read(Locked("tidy"), "0002_tidy");

        await Assert.That(set.Replayable).IsNull();
        await Assert.That(Said(set)).StartsWith("ORM232 ");
        await Assert.That(set.Diagnostics.Count).IsEqualTo(1);
    }

    private static MigrationDirectoryFile Source(string name) =>
        new(Folder + name + ".goml", $"text of {name[(name.IndexOf('_') + 1)..]}\n");

    private static string Locked(params string[] names) =>
        Header + string.Concat(names.Select(x => $"{x} {MigrationHash.Of($"text of {x}\n")} 1\n"));

    private static MigrationSet Read(string? lockText, params string[] files) =>
        MigrationSet.Read([
            .. files.Select(Source),
            .. lockText is null
                ? Array.Empty<MigrationDirectoryFile>()
                : [new MigrationDirectoryFile(Folder + "migrations.lock", lockText)],
        ]);

    private static string Said(MigrationSet set) =>
        string.Join(
            "\n",
            set.Diagnostics.Select(x =>
                $"{x.Descriptor.Id} {x.Location!.FilePath.Split('/')[^1]}"
                + $"({x.Location.LineSpan.Start.Line + 1},{x.Location.LineSpan.Start.Character + 1}): {x.Message}"
            )
        );
}
