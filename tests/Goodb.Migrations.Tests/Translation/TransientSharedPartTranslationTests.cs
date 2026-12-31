using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// Feature 040: between two statements of a migration a reference may not fit its target. What it falls back to there
/// is not taken for columns that it had.
/// </summary>
public sealed class TransientSharedPartTranslationTests
{
    private const string Beside = """
        create module school
        create entity Tenant { id: Int @primary }
        create entity Region { id: Int @primary }
        create entity Student { id: Int @primary; tenant: Tenant; rules { unique(tenant, id) } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id) }
        """;

    private const string InTheKey = """
        create module school
        create entity Tenant { id: Int @primary }
        create entity Region { id: Int @primary }
        create entity Student { id: Int; tenant: Tenant; rules { primary(tenant, id) } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id) }
        """;

    private const string Booking = """
        create module app
        create entity Room { id: Int @primary }
        create entity Booking { id: Int @primary; room: Room by (code); rules { index(room, id) } }

        """;

    private static readonly IMigrationDatabase[] Databases =
    [
        PostgreSqlMigrationDatabase.Instance,
        SqliteMigrationDatabase.Instance,
    ];

    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task A_shared_part_that_changes_on_both_sides_keeps_the_columns_of_the_reference(
        string school
    )
    {
        const string Change =
            "module school\n"
            + "alter entity Student { alter tenant: Region }\n"
            + "alter entity Enrollment { alter tenant: Region }";

        foreach (var database in Databases)
        {
            var migration = PrepareLast(database, school, Change);
            var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

            await Assert.That(migration.Unwritable).IsNull();
            await Assert.That(migration.Drops).IsEmpty();
            await Assert.That(sql).DoesNotContain("DROP COLUMN");
            await Assert.That(sql).DoesNotContain("ADD COLUMN");
            await Assert.That(sql).DoesNotContain("FOREIGN KEY ()");
        }
    }

    // The database keeps the key of the reference until the second side, under the names that its columns have by then.
    [Test]
    [Arguments("alter entity Enrollment { rename student to pupil }")]
    [Arguments("alter entity Student { rename id to number }")]
    [Arguments(
        "alter entity Student { rename id to aside; rename tenant to id; rename aside to tenant }"
    )]
    [Arguments("rename entity Student to Pupil")]
    public async Task A_rename_between_the_two_sides_keeps_the_key_of_the_reference(string rename)
    {
        var change =
            "module school\n"
            + "alter entity Student { alter tenant: Region }\n"
            + rename
            + "\nsql { SELECT 1 }\n"
            + "alter entity Enrollment { alter tenant: Region }";

        foreach (var database in Databases)
        {
            var migration = PrepareLast(database, InTheKey, change);
            var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

            await Assert.That(migration.Unwritable).IsNull();
            await Assert.That(migration.Drops).IsEmpty();
            await Assert.That(sql).DoesNotContain("DROP COLUMN");
            await Assert.That(sql).DoesNotContain("ADD COLUMN");

            await Assert
                .That(sql)
                .DoesNotContain("DROP CONSTRAINT \"enrollment_tenant_id_student_id_fkey\"");
        }
    }

    // The key of a single column, which the reference falls back to, is not of the schema on either side.
    [Test]
    [Arguments("sql { SELECT 1 }")]
    [Arguments("declare { alter entity Tenant { add name: String? } } run { sql { SELECT 1 } }")]
    public async Task No_key_of_the_fallback_is_made_between_the_two_sides(string between)
    {
        var change =
            "module school\n"
            + "alter entity Student { alter tenant: Region }\n"
            + between
            + "\nalter entity Enrollment { alter tenant: Region }";

        var migration = PrepareLast(PostgreSqlMigrationDatabase.Instance, Beside, change);
        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(sql).DoesNotContain("enrollment_student_id_fkey");
        await Assert.That(sql).DoesNotContain("enrollment_tenant_id_student_id_fkey");
    }

    // Under the same names, what the reference falls back to is left as it is, which a 'declare' after it takes as made.
    [Test]
    public async Task A_later_declare_changes_the_columns_of_the_reference_where_it_stands()
    {
        const string Change =
            "module school\n"
            + "alter entity Student { alter tenant: Region }\n"
            + "declare { alter entity Student { alter id: String @primary } } run { sql { SELECT 1 } }\n"
            + "alter entity Enrollment { alter tenant: Region }";

        var migration = PrepareLast(PostgreSqlMigrationDatabase.Instance, Beside, Change);
        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Unwritable).IsNull();

        await Assert
            .That(sql[..sql.IndexOf("SELECT 1", StringComparison.Ordinal)])
            .DoesNotContain("\"student_id\" TYPE");
    }

    // Under other names, the columns are those that it had, and they change where the statement that changes them stands.
    [Test]
    public async Task A_later_widening_of_the_key_changes_the_column_of_the_reference_where_it_stands()
    {
        const string Change =
            "module school\n"
            + "alter entity Student { alter tenant: Region }\n"
            + "sql { SELECT 1 }\n"
            + "alter entity Student { alter id: Long }\n"
            + "alter entity Enrollment { alter tenant: Region }";

        var migration = PrepareLast(PostgreSqlMigrationDatabase.Instance, InTheKey, Change);
        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));
        var before = sql[..sql.IndexOf("SELECT 1", StringComparison.Ordinal)];

        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(before).DoesNotContain("\"student_id\" TYPE");
        await Assert.That(sql).Contains("\"student_id\" TYPE");
    }

    [Test]
    [Arguments(Booking + "alter entity Room { add code: String @unique }")]
    [Arguments(
        Booking
            + "alter entity Room { add number: Int = 1 }\n"
            + "alter entity Room { add code: String @unique }"
    )]
    public async Task A_reference_by_a_part_that_a_later_statement_adds_is_made_over_its_column(
        string text
    )
    {
        foreach (var database in Databases)
        {
            var migration = PrepareLast(database, text);
            var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

            await Assert.That(migration.Unwritable).IsNull();
            await Assert.That(migration.Drops).IsEmpty();
            await Assert.That(sql).Contains("\"room_code\"");
            await Assert.That(sql).DoesNotContain("\"room_id\"");

            // SQLite makes the key by a rebuild, of which there is no text here: conformance reads its tables.
            if (database == PostgreSqlMigrationDatabase.Instance)
            {
                await Assert.That(sql).Contains("FOREIGN KEY (\"room_code\")");
            }
        }
    }

    private static PreparedMigration PrepareLast(
        IMigrationDatabase database,
        params string[] texts
    ) => PrepareDirectory(database, texts).InFileOrder.Migrations[^1];

    private static PreparedDirectory PrepareDirectory(
        IMigrationDatabase database,
        params string[] texts
    )
    {
        var reading = ReadableDirectory.From(Files(texts));

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, database);
    }

    private static List<MigrationDirectoryFile> Files(params string[] texts)
    {
        var lines = texts.Select(
            (text, index) => $"m{index + 1} {MigrationHash.Of(text).Value} 1\n"
        );

        return texts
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
    }
}
