using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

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
        await Assert.That(set.IsInOrder).IsTrue();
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
                "ORM231 0002_add_phone.goqm(1,1): 0002_add_email and 0002_add_phone both have number 2. "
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
                ORM232 0002_add_email.goqm(1,1): There is no migration 1: 0002_add_email is the first.
                ORM232 0004_tidy.goqm(1,1): There is no migration 3: 0002_add_email is followed by 0004_tidy.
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
                "ORM233 0002_add_phone.goqm(1,1): 0001_add_phone and 0002_add_phone have one name. "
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

        await Assert.That(set.IsInOrder).IsFalse();

        await Assert
            .That(Said(set))
            .IsEqualTo(
                $"ORM234 {name}.goqm(1,1): '{name}.goqm' is not the name of a migration, which is its number in at least "
                    + "four digits, '_' and a name of a-z, 0-9 and '_', such as 0001_create_shop.goqm."
            );
    }

    [Test]
    public async Task Refuses_migrations_without_a_lock()
    {
        var set = Read(lockText: null, "0001_create_shop");

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 0001_create_shop.goqm(1,1): There is no migrations.lock beside the migrations. "
                    + "Run 'goodb migration lock'."
            );
    }

    [Test]
    public async Task Refuses_a_second_lock()
    {
        var set = MigrationSet.Read(
            [Source("0001_create_shop")],
            [
                new MigrationDirectoryFile(Folder + "migrations.lock", Locked("create_shop")),
                new MigrationDirectoryFile("/other/migrations.lock", Header),
            ],
            NamingConvention.SnakeCase
        );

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
                    + "Run 'goodb migration rebase' or 'lock'."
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
                    + "Run 'goodb migration rebase' or 'lock'."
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
                    + "Run 'goodb migration rebase' or 'lock'."
            );
    }

    [Test]
    public async Task Refuses_another_naming_convention_than_that_of_the_project()
    {
        var set = MigrationSet.Read(
            [Source("0001_create_shop")],
            [new MigrationDirectoryFile(Folder + "migrations.lock", Locked("create_shop"))],
            NamingConvention.Verbatim
        );

        await Assert
            .That(Said(set))
            .IsEqualTo(
                "ORM234 migrations.lock(1,1): The migrations were written under the naming convention snake_case and the "
                    + "project has verbatim. A project with migrations cannot change its GoodbNamingConvention."
            );
    }

    [Test]
    public async Task Warns_of_a_hash_that_is_stale()
    {
        var set = MigrationSet.Read(
            [
                Source("0001_create_shop"),
                new MigrationDirectoryFile(Folder + "0002_tidy.goqm", "edited"),
            ],
            [new MigrationDirectoryFile(Folder + "migrations.lock", Locked("create_shop", "tidy"))],
            NamingConvention.SnakeCase
        );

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
        var set = MigrationSet.Read(
            [new MigrationDirectoryFile(Folder + "0001_tidy.goqm", "\uFEFFtext of tidy\r\n")],
            [new MigrationDirectoryFile(Folder + "migrations.lock", Locked("tidy"))],
            NamingConvention.SnakeCase
        );

        await Assert.That(Said(set)).IsEqualTo(string.Empty);
    }

    // The order of the lines cannot be judged while the numbers of the files do not say one.
    [Test]
    public async Task Leaves_the_lines_of_the_lock_alone_while_the_numbers_are_wrong()
    {
        var set = Read(Locked("tidy"), "0002_tidy");

        await Assert.That(set.IsInOrder).IsFalse();
        await Assert.That(Said(set)).StartsWith("ORM232 ");
        await Assert.That(set.Diagnostics.Count).IsEqualTo(1);
    }

    private static MigrationDirectoryFile Source(string name) =>
        new(Folder + name + ".goqm", $"text of {name[(name.IndexOf('_') + 1)..]}\n");

    private static string Locked(params string[] names) =>
        Header + string.Concat(names.Select(x => $"{x} {MigrationHash.Of($"text of {x}\n")} 1\n"));

    private static MigrationSet Read(string? lockText, params string[] files) =>
        MigrationSet.Read(
            [.. files.Select(Source)],
            lockText is null
                ? []
                : [new MigrationDirectoryFile(Folder + "migrations.lock", lockText)],
            NamingConvention.SnakeCase
        );

    private static string Said(MigrationSet set) =>
        string.Join(
            "\n",
            set.Diagnostics.Select(x =>
                $"{x.Descriptor.Id} {x.Location!.FilePath.Split('/')[^1]}"
                + $"({x.Location.LineSpan.Start.Line + 1},{x.Location.LineSpan.Start.Character + 1}): {x.Message}"
            )
        );
}
