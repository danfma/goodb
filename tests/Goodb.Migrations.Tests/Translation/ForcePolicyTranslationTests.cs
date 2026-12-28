using System;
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
/// Feature 082: SQL translation, destructive checks, data-statement wrapping, and script text for <c>force: true</c>.
/// </summary>
public sealed class ForcePolicyTranslationTests
{
    private const string UnforcedCreated = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id)
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          name: String?;
        }
        """;

    private const string ForcedCreated = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id, force: true)
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          name: String?;
        }
        """;

    [Test]
    public async Task Gaining_force_emits_only_FORCE_without_recreating_policy_and_is_not_destructive()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            UnforcedCreated,
            """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id);
              add @postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.HasForcedTables).IsTrue();
        await Assert.That(sql).IsEqualTo("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");
        await Assert.That(sql).DoesNotContain("DROP POLICY").And.DoesNotContain("CREATE POLICY");
    }

    [Test]
    public async Task Losing_force_emits_only_NO_FORCE_without_recreating_policy_and_requires_allow_destructive()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id, force: true);
              add @postgres::policy(tenant_id == session::tenant_id);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsNotEmpty();
        await Assert.That(migration.HasForcedTables).IsTrue();
        await Assert
            .That(sql)
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert.That(sql).DoesNotContain("DROP POLICY").And.DoesNotContain("CREATE POLICY");
    }

    [Test]
    public async Task Dropping_last_forced_policy_also_emits_NO_FORCE_before_DISABLE()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsNotEmpty();
        await Assert
            .That(sql)
            .Contains("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql)
            .Contains("DROP POLICY IF EXISTS \"venue_policy\" ON \"app\".\"venue\"");

        await Assert.That(sql).Contains("DISABLE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Fill_and_data_statements_over_forced_table_wrap_in_NO_FORCE_and_FORCE()
    {
        var fill = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            alter entity Venue { alter name: String = "unnamed"; }
            """
        );

        var fillSql = fill.Statements.Select(x => x.Sql).ToList();

        await Assert
            .That(fillSql)
            .IsEquivalentTo([
                "ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY",
                "UPDATE \"app\".\"venue\" SET \"name\" = 'unnamed' WHERE \"name\" IS NULL",
                "ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY",
                "ALTER TABLE \"app\".\"venue\" ALTER COLUMN \"name\" SET NOT NULL",
            ]);

        var update = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            ForcedCreated,
            """
            module app;
            update Venue v where v.id > 0 set { v.name = "updated" }
            """
        );

        var updateSql = update.Statements.Select(x => x.Sql).ToList();

        await Assert
            .That(updateSql[0])
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert.That(updateSql[1]).Contains("UPDATE \"app\".\"venue\"");

        await Assert
            .That(updateSql[2])
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Script_emits_row_security_off_only_when_database_has_forced_tables()
    {
        var unforcedScript = ScriptOf(
            UnforcedCreated,
            "module app; update Venue v where v.id > 0 set { v.name = \"x\" }"
        );

        var forcedScript = ScriptOf(
            ForcedCreated,
            "module app; postgres::sql { SELECT 1; }",
            "without transaction; postgres::sql { CREATE INDEX CONCURRENTLY idx_venue_name ON app.venue (name); }"
        );

        await Assert
            .That(unforcedScript)
            .DoesNotContain("row_security")
            .And.DoesNotContain("FORCE ROW LEVEL SECURITY");

        await Assert.That(forcedScript).Contains("SET LOCAL row_security = off;");
        await Assert
            .That(forcedScript)
            .Contains(
                "SELECT 1\n;\nSET standard_conforming_strings = on;\nSET LOCAL row_security = off;"
            );
        await Assert.That(forcedScript).Contains("SET row_security = off;");
        await Assert
            .That(forcedScript)
            .Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY;");
    }

    [Test]
    public async Task Adopted_forced_entity_puts_FORCE_in_script_comments()
    {
        var script = ScriptOf(
            """
            create module app;
            create session tenant_id: Uuid;
            external entity Venue {
              id: Int @primary;
              tenant_id: Uuid;
            }
            """,
            """
            module app;
            adopt @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
            }
            """
        );

        await Assert
            .That(script)
            .Contains("-- ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY;");
    }

    [Test]
    public async Task Adding_foreign_key_between_forced_tables_wraps_in_NO_FORCE_and_FORCE()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            """
            create module app;
            create session tenant_id: Uuid;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              tags: Set<String>(table: "venue_tags");
            }
            """
        );

        var sql = migration.Statements.Select(x => x.Sql).ToList();
        var fkIndex = sql.FindIndex(x => x.Contains("ADD CONSTRAINT \"venue_tags_venue_id_fkey\""));

        await Assert.That(fkIndex).IsGreaterThanOrEqualTo(2);

        await Assert
            .That(sql[fkIndex - 2])
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" NO FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql[fkIndex - 1])
            .IsEqualTo("ALTER TABLE \"app\".\"venue_tags\" NO FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql[fkIndex + 1])
            .IsEqualTo("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY");

        await Assert
            .That(sql[fkIndex + 2])
            .IsEqualTo("ALTER TABLE \"app\".\"venue_tags\" FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Sqlite_emits_nothing_for_force_true()
    {
        var migration = PrepareLast(
            SqliteMigrationDatabase.Instance,
            UnforcedCreated,
            """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id);
              add @postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        await Assert.That(migration.Statements).IsEmpty();
        await Assert.That(migration.Drops).IsEmpty();
    }

    private static PreparedDirectory DirectoryOf(IMigrationDatabase database, params string[] texts)
    {
        var lines = texts.Select((x, i) => $"m{i + 1} {MigrationHash.Of(x).Value} 1\n");

        var files = texts
            .Select((x, i) => new MigrationDirectoryFile($"migrations/{i + 1:D4}_m{i + 1}.goml", x))
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        var reading = ReadableDirectory.From(files);

        return reading.Directory is { } readable
            ? PreparedDirectory.Of(readable, database)
            : throw new InvalidOperationException(
                string.Join('\n', reading.Diagnostics.Select(x => x.Message))
            );
    }

    private static PreparedMigration PrepareLast(IMigrationDatabase database, params string[] texts)
    {
        var replay = DirectoryOf(database, texts).InFileOrder;

        return replay.Migrations.Count == texts.Length && replay.Migrations[^1].Unwritable is null
            ? replay.Migrations[^1]
            : throw new InvalidOperationException(
                string.Join(
                    '\n',
                    replay
                        .Replay.Diagnostics.Select(x => x.Message)
                        .Concat(replay.Migrations.Select(x => x.Unwritable?.Message))
                )
            );
    }

    private static string ScriptOf(params string[] texts)
    {
        var directory = DirectoryOf(PostgreSqlMigrationDatabase.Instance, texts);
        var report = MigrationScript.Write(directory.Sequence, "1", allowDestructive: true);

        return report.Script
            ?? throw new InvalidOperationException(report.Refusal?.Message ?? "No script written.");
    }
}
