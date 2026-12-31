using System;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// Feature 084: SQL translation, scriptability, destructive checks, and PostgreSQL-only detection for
/// <c>@when_deleted(delete | null)</c>.
/// </summary>
public sealed class WhenDeletedTranslationTests
{
    private const string Initial = """
        create module app
        create entity Account { id: Int @primary }
        create entity Lead { id: Int @primary }
        create entity Contract {
            id: Int @primary
            account: Account
            lead: Lead?
        }
        """;

    private const string ChangeRules = """
        module app
        alter entity Contract {
            alter account: Account @when_deleted(delete)
            alter lead: Lead? @when_deleted(null)
        }
        """;

    [Test]
    public async Task PostgreSql_recreates_foreign_key_on_rule_change_and_is_not_destructive()
    {
        var migration = PrepareLast(PostgreSqlMigrationDatabase.Instance, Initial, ChangeRules);
        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(sql).Contains("DROP CONSTRAINT");
        await Assert.That(sql).Contains("ON DELETE CASCADE");
        await Assert.That(sql).Contains("ON DELETE SET NULL");
    }

    [Test]
    public async Task Sqlite_adds_new_reference_with_when_deleted_in_place_and_scripts_it()
    {
        const string addRef = """
            module app
            alter entity Contract {
                add sponsor: Account? @when_deleted(delete)
                add backup: Lead? @when_deleted(null)
            }
            """;

        var prepared = PrepareDirectory(SqliteMigrationDatabase.Instance, Initial, addRef);
        var script = MigrationScript.Write(prepared.Sequence, "1", from: 2);

        await Assert.That(script.Refusal).IsNull();

        await Assert
            .That(script.Script!)
            .Contains("REFERENCES \"app.account\" (\"id\") ON DELETE CASCADE");

        await Assert
            .That(script.Script!)
            .Contains("REFERENCES \"app.lead\" (\"id\") ON DELETE SET NULL");
    }

    [Test]
    public async Task Sqlite_rule_change_on_existing_reference_requires_rebuild_and_script_refuses_ORM243()
    {
        var prepared = PrepareDirectory(SqliteMigrationDatabase.Instance, Initial, ChangeRules);
        var migration = prepared.InFileOrder.Migrations[^1];

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.Unwritable).IsNull();

        var script = MigrationScript.Write(prepared.Sequence, "1", from: 2);

        await Assert.That(script.Refusal?.Code).IsEqualTo("ORM243");
    }

    [Test]
    public async Task Shared_part_null_migration_detects_PostgreSql_alone_and_refuses_Sqlite()
    {
        const string pgOnly = """
            create module app
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }
            create entity Contract {
                id: Int @primary
                tenant_id: Int
                lead: Lead? by (tenant_id shared, id) @when_deleted(null)
            }
            """;

        var reading = ReadDirectory(pgOnly);

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(reading.Directory!.Target).IsEqualTo(TargetDatabase.PostgreSql);

        var pg = PreparedDirectory
            .Of(reading.Directory, PostgreSqlMigrationDatabase.Instance)
            .InFileOrder.Migrations[^1];

        var pgSql = string.Join('\n', pg.Statements.Select(x => x.Sql));

        await Assert.That(pg.Unwritable).IsNull();
        await Assert.That(pgSql).Contains("ON DELETE SET NULL (\"lead_id\")");

        var sqlite = PreparedDirectory
            .Of(reading.Directory, SqliteMigrationDatabase.Instance)
            .InFileOrder.Migrations[^1];

        await Assert.That(sqlite.Unwritable?.Message).Contains("GoodbDatabase");
    }

    // The tool refuses SQLite for such a directory before it looks at the database, so no comparison with one has a rule
    // that SQLite cannot write (ORM598).
    [Test]
    [Arguments("alter entity app.Contract { alter lead: Lead? by (tenant_id shared, id) }")]
    [Arguments("drop entity app.Contract")]
    public async Task Shared_part_null_that_a_later_migration_takes_away_is_of_PostgreSql_alone_too(
        string later
    )
    {
        const string first = """
            create module app
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }
            create entity Contract {
                id: Int @primary
                tenant_id: Int
                lead: Lead? by (tenant_id shared, id) @when_deleted(null)
            }
            """;

        var reading = ReadDirectory(first, later);

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(reading.Directory!.Target).IsEqualTo(TargetDatabase.PostgreSql);
    }

    [Test]
    public async Task Altering_table_with_existing_shared_part_null_refuses_Sqlite_without_throwing()
    {
        const string first = """
            create module app
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }
            create entity Contract {
                id: Int @primary
                tenant_id: Int
                lead: Lead? by (tenant_id shared, id) @when_deleted(null)
            }
            """;

        const string second = """
            alter entity app.Contract {
                add note: String?
            }
            """;

        var reading = ReadDirectory(first, second);

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();

        var migrations = PreparedDirectory
            .Of(reading.Directory!, SqliteMigrationDatabase.Instance)
            .InFileOrder.Migrations;

        await Assert.That(migrations[0].Unwritable?.Message).Contains("GoodbDatabase");
        await Assert.That(migrations[1].Unwritable?.Message).Contains("GoodbDatabase");
    }

    [Test]
    public async Task Migration_over_another_table_is_not_refused_on_Sqlite_after_shared_part_null_table()
    {
        const string first = """
            create module app
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }
            create entity Contract {
                id: Int @primary
                tenant_id: Int
                lead: Lead? by (tenant_id shared, id) @when_deleted(null)
            }
            create entity Other {
                id: Int @primary
                title: String
            }
            """;

        const string second = """
            alter entity app.Other {
                add note: String?
            }
            """;

        var reading = ReadDirectory(first, second);

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();

        var migrations = PreparedDirectory
            .Of(reading.Directory!, SqliteMigrationDatabase.Instance)
            .InFileOrder.Migrations;

        await Assert.That(migrations[0].Unwritable?.Message).Contains("GoodbDatabase");
        await Assert.That(migrations[1].Unwritable).IsNull();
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
        var reading = ReadDirectory(texts);

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, database);
    }

    private static DirectoryReading ReadDirectory(params string[] texts)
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

        return ReadableDirectory.From(files);
    }
}
