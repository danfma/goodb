using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes for <c>@foreign_key(name: "…")</c>, and what it does to the database.</summary>
public sealed class CreateForeignKeyNameTests
{
    [Test]
    public async Task A_first_migration_writes_the_name_after_the_key_and_before_the_delete_rule()
    {
        var text = Schemas.Created(
            [],
            """
            module app
            entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }
            entity Booking {
              id: Int @primary
              tenant_id: Int
              room: Room by (tenant_id shared, code) @when_deleted(delete) @foreign_key(name: "fk_booking_room")
            }
            """
        );

        await Assert
            .That(text)
            .Contains(
                "room: Room by (tenant_id shared, code) @foreign_key(name: \"fk_booking_room\") @when_deleted(delete)"
            );
    }

    [Test]
    public async Task A_name_that_is_given_changed_or_removed_renames_the_key_and_drops_nothing()
    {
        var initial = Schemas.Created([], WithName(null));
        var given = Schemas.Created([initial], WithName("fk_student"));
        var changed = Schemas.Created([initial, given], WithName("fk_pupil"));
        var removed = Schemas.Created([initial, given, changed], WithName(null));

        await Assert
            .That(given)
            .Contains("alter student: Student @foreign_key(name: \"fk_student\")");

        await Assert
            .That(changed)
            .Contains("alter student: Student @foreign_key(name: \"fk_pupil\")");

        await Assert.That(removed).Contains("alter student: Student\n");
        await Assert.That(removed).DoesNotContain("@foreign_key");

        await Assert
            .That(PostgreSqlOf(initial, given))
            .Contains("RENAME CONSTRAINT")
            .And.Contains("fk_student")
            .And.DoesNotContain("DROP CONSTRAINT");

        await Assert.That(PostgreSqlOf(initial, given, changed)).Contains("fk_pupil");

        await Assert
            .That(PostgreSqlOf(initial, given, changed, removed))
            .Contains("booking_student_id_fkey");
    }

    [Test]
    public async Task A_name_that_stays_is_no_change()
    {
        var initial = Schemas.Created([], WithName("fk_student"));

        await Assert
            .That(Schemas.Created([initial], WithName("fk_student")))
            .DoesNotContain("alter ");
    }

    // A derived name follows the column, and one that is written does not.
    [Test]
    public async Task A_name_that_is_written_stays_when_the_member_is_renamed()
    {
        const string rename = """
            module app
            alter entity Booking { rename student to pupil
            }
            """;

        var written = Schemas.Created([], WithName("fk_student"));
        var derived = Schemas.Created([], WithName(null));

        await Assert.That(PostgreSqlOf(written, rename)).DoesNotContain("RENAME CONSTRAINT");
        await Assert.That(PostgreSqlOf(derived, rename)).Contains("booking_pupil_id_fkey");
    }

    private static string WithName(string? name)
    {
        var annotation = name is null ? "" : $" @foreign_key(name: \"{name}\")";

        return $$"""
            module app
            entity Student { id: Int @primary }
            entity Booking { id: Int @primary; student: Student{{annotation}} }
            """;
    }

    private static string PostgreSqlOf(params string[] texts)
    {
        var lines = texts.Select(
            (text, index) => $"m{index + 1} {MigrationHash.Of(text).Value} 1\n"
        );

        var files = texts
            .Select(
                (text, index) =>
                    new MigrationDirectoryFile($"migrations/{index + 1:D4}_m{index + 1}.goml", text)
            )
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        var directory = PreparedDirectory.Of(
            ReadableDirectory.From(files).Directory!,
            PostgreSqlMigrationDatabase.Instance
        );

        return string.Join(
            '\n',
            directory.InFileOrder.Migrations[^1].Statements.Select(x => x.Sql)
        );
    }
}
