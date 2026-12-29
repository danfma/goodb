using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 084: end-to-end migrations (<c>apply</c>, <c>script</c>, <c>baseline</c>, <c>status</c>), SQLite rebuilds
/// preserving child rows, and adopted databases with <c>ON DELETE CASCADE</c> before and after the schema declares it,
/// on real PostgreSQL and SQLite.
/// </summary>
public sealed class WhenDeletedMigrationConformanceTests
{
    private const string BaseSchema = """
        create module app;
        create entity Account { id: Int @primary; name: String; }
        create entity Lead { id: Int @primary; name: String; }
        create entity Contract {
            id: Int @primary;
            account: Account;
            lead: Lead?;
        }
        """;

    private const string ToCascadeAndNull = """
        module app;
        alter entity Contract {
            alter account: Account @when_deleted(delete);
            alter lead: Lead? @when_deleted(null);
        }
        """;

    private const string BackToDefault = """
        module app;
        alter entity Contract {
            alter account: Account;
            alter lead: Lead?;
        }
        """;

    private const string RemedySchema = """
        create module app;
        create entity Account {
            id: Int @primary;
            tags: Set<String>(table: "account_tags");
        }
        create entity Contract {
            id: Int @primary;
            account: Account @when_deleted(delete);
        }
        """;

    [Test]
    public async Task Changing_delete_rules_applies_without_losing_rows_on_PostgreSql_and_Sqlite()
    {
        // PostgreSQL: initial -> cascade/null -> verify behavior -> back to default.
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        var pgFirst = await pgApplier.ApplyAsync(PgDirectory(BaseSchema));

        await Assert.That(pgFirst.Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            INSERT INTO app.account VALUES (1, 'A'), (2, 'B');
            INSERT INTO app.lead VALUES (10, 'L1'), (20, 'L2');
            INSERT INTO app.contract VALUES (100, 1, 10), (101, 2, 20);
            """
        );

        var pgSecond = await pgApplier.ApplyAsync(PgDirectory(BaseSchema, ToCascadeAndNull));

        await Assert.That(pgSecond.Refusal).IsNull();

        // Rows preserved after rule change.
        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT id || ':' || account_id || ':' || coalesce(lead_id::text, '-') FROM app.contract ORDER BY id"
                )
            )
            .IsEquivalentTo(["100:1:10", "101:2:20"]);

        // New rules are active on PostgreSQL.
        await pg.ExecuteAsync(
            "DELETE FROM app.lead WHERE id = 20; DELETE FROM app.account WHERE id = 1;"
        );

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT id || ':' || account_id || ':' || coalesce(lead_id::text, '-') FROM app.contract ORDER BY id"
                )
            )
            .IsEquivalentTo(["101:2:-"]);

        // Revert to default rule and check status is UpToDate.
        var pgThird = await pgApplier.ApplyAsync(
            PgDirectory(BaseSchema, ToCascadeAndNull, BackToDefault)
        );

        await Assert.That(pgThird.Refusal).IsNull();

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            BaseSchema,
            ToCascadeAndNull,
            BackToDefault
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();
        await Assert.That(pgStatus.Warnings).IsEmpty();

        // SQLite: initial -> cascade/null (rebuild) -> verify behavior -> back to default (rebuild).
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(BaseSchema);

        await sq.ExecuteAsync(
            """
            INSERT INTO "app.account" VALUES (1, 'A'), (2, 'B');
            INSERT INTO "app.lead" VALUES (10, 'L1'), (20, 'L2');
            INSERT INTO "app.contract" VALUES (100, 1, 10), (101, 2, 20);
            """
        );

        await sq.AppliesAsync(BaseSchema, ToCascadeAndNull);

        await Assert
            .That(await sq.DataAsync("app.contract"))
            .IsEquivalentTo(["1|100|10", "2|101|20"]);

        await sq.ExecuteAsync(
            "DELETE FROM \"app.lead\" WHERE id = 20; DELETE FROM \"app.account\" WHERE id = 1;"
        );

        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["2|101|NULL"]);

        await sq.AppliesAsync(BaseSchema, ToCascadeAndNull, BackToDefault);

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            BaseSchema,
            ToCascadeAndNull,
            BackToDefault
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Divergences).IsEmpty();
        await Assert.That(sqStatus.Warnings).IsEmpty();
    }

    [Test]
    public async Task Sqlite_rebuild_of_parent_with_cascading_child_loses_no_child_row()
    {
        const string initial = """
            create module app;
            create entity Account { id: Int @primary; code: String; }
            create entity Contract {
                id: Int @primary;
                account: Account @when_deleted(delete);
            }
            """;

        // Adding @unique on parent forces a 12-step table rebuild of Account on SQLite.
        const string rebuildParent = """
            module app;
            alter entity Account { add unique(code); }
            """;

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(initial);

        await sq.ExecuteAsync(
            """
            INSERT INTO "app.account" VALUES (1, 'a1'), (2, 'a2');
            INSERT INTO "app.contract" VALUES (100, 1), (101, 2);
            """
        );

        await sq.AppliesAsync(initial, rebuildParent);

        // Child rows must still be intact after parent table rebuild!
        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["1|100", "2|101"]);

        // Foreign keys are back ON after rebuild, and cascade still works.
        await Assert.That(await sq.ForeignKeysOfASessionAsync()).IsEqualTo(1);
        await sq.ExecuteAsync("DELETE FROM \"app.account\" WHERE id = 1;");
        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["2|101"]);
    }

    [Test]
    public async Task Adopted_database_with_CASCADE_before_and_after_schema_declares_it_on_PostgreSql_and_Sqlite()
    {
        const string withoutRule = """
            create module app;
            create entity Account { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                account: Account;
            }
            """;

        const string declareRule = """
            module app;
            alter entity Contract {
                alter account: Account @when_deleted(delete);
            }
            """;

        // --- PostgreSQL ---
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.account (id integer PRIMARY KEY);
            CREATE TABLE app.contract (
                id integer PRIMARY KEY,
                account_id integer NOT NULL REFERENCES app.account (id) ON DELETE CASCADE
            );
            INSERT INTO app.account VALUES (1);
            INSERT INTO app.contract VALUES (10, 1);
            """
        );

        var pgBaseline = await new MigrationRecorder(
            PgDirectory(withoutRule),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(pgBaseline.Refusal).IsNull();

        // Before the schema says @when_deleted(delete): remark at most, NEVER a failure/divergence.
        var pgBefore = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            withoutRule
        );

        await Assert.That(pgBefore.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgBefore.Divergences).IsEmpty();
        await Assert.That(string.Join('\n', pgBefore.Warnings)).Contains("ON DELETE CASCADE");

        // After the schema says @when_deleted(delete): apply succeeds, rows stay, status is clean.
        var pgApply = await new MigrationApplier(
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(PgDirectory(withoutRule, declareRule));

        await Assert.That(pgApply.Refusal).IsNull();

        await Assert
            .That(await pg.RowsAsync("SELECT id::text FROM app.contract"))
            .IsEquivalentTo(["10"]);

        var pgAfter = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            withoutRule,
            declareRule
        );

        await Assert.That(pgAfter.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgAfter.Divergences).IsEmpty();
        await Assert.That(pgAfter.Warnings).IsEmpty();

        // --- SQLite ---
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES "app.account" (id) ON DELETE CASCADE
            );
            INSERT INTO "app.account" VALUES (1);
            INSERT INTO "app.contract" VALUES (10, 1);
            """
        );

        var sqBaseline = await new MigrationRecorder(
            SqliteDirectory(withoutRule),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(sqBaseline.Refusal).IsNull();

        // Before the schema says @when_deleted(delete): remark at most, NEVER a failure/divergence.
        var sqBefore = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            withoutRule
        );

        await Assert.That(sqBefore.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqBefore.Divergences).IsEmpty();
        await Assert.That(string.Join('\n', sqBefore.Warnings)).Contains("ON DELETE CASCADE");

        // After the schema says @when_deleted(delete): apply rebuilds cleanly without ORM249 or lost rows!
        var sqApply = await new MigrationApplier(
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).ApplyAsync(SqliteDirectory(withoutRule, declareRule));

        await Assert.That(sqApply.Refusal).IsNull();
        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["1|10"]);

        var sqAfter = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            withoutRule,
            declareRule
        );

        await Assert.That(sqAfter.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqAfter.Divergences).IsEmpty();
        await Assert.That(sqAfter.Warnings).IsEmpty();
    }

    [Test]
    public async Task Status_reports_ORM598_when_declared_rule_differs_in_database_on_PostgreSql_and_Sqlite()
    {
        const string withCascade = """
            create module app;
            create entity Account { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                account: Account @when_deleted(delete);
            }
            """;

        // PostgreSQL: DB has NO ACTION while schema declares @when_deleted(delete).
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.account (id integer PRIMARY KEY);
            CREATE TABLE app.contract (
                id integer PRIMARY KEY,
                account_id integer NOT NULL REFERENCES app.account (id)
            );
            """
        );

        var pgBaseline = await new MigrationRecorder(
            PgDirectory(withCascade),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(pgBaseline.Refusal).IsNull();
        await Assert.That(string.Join('\n', pgBaseline.Notes)).Contains("ON DELETE CASCADE");

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            withCascade
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).Contains("ORM598");

        // SQLite: DB has NO ACTION while schema declares @when_deleted(delete).
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES "app.account" (id)
            );
            """
        );

        var sqBaseline = await new MigrationRecorder(
            SqliteDirectory(withCascade),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(sqBaseline.Refusal).IsNull();
        await Assert.That(string.Join('\n', sqBaseline.Notes)).Contains("ON DELETE CASCADE");

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            withCascade
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).Contains("ORM598");
    }

    [Test]
    public async Task Status_reports_ORM598_when_PostgreSql_shared_set_null_columns_differ()
    {
        const string pgShared = """
            create module app;
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }
            create entity Contract {
                id: Int @primary;
                tenant_id: Int;
                lead: Lead? by (tenant_id shared, id) @when_deleted(null);
            }
            """;

        await using var pg = await AppliedDatabase.CreateAsync();

        // DB has plain ON DELETE SET NULL instead of ON DELETE SET NULL (lead_id).
        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.lead (id integer PRIMARY KEY, tenant_id integer NOT NULL, UNIQUE (tenant_id, id));
            CREATE TABLE app.contract (
                id integer PRIMARY KEY,
                tenant_id integer NOT NULL,
                lead_id integer,
                FOREIGN KEY (tenant_id, lead_id) REFERENCES app.lead (tenant_id, id) ON DELETE SET NULL
            );
            """
        );

        var directory = PgDirectory(pgShared, target: TargetDatabase.PostgreSql);

        var baseline = await new MigrationRecorder(
            directory,
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        var status = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            TargetDatabase.PostgreSql,
            pgShared
        );

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).Contains("ORM598");

        var message = string.Join('\n', status.Divergences.Select(x => x.Message));

        const string fixSetNull =
            "ALTER TABLE \"app\".\"contract\" DROP CONSTRAINT \"contract_tenant_id_lead_id_fkey\", "
            + "ADD CONSTRAINT \"contract_tenant_id_lead_id_fkey\" "
            + "FOREIGN KEY (\"tenant_id\", \"lead_id\") REFERENCES \"app\".\"lead\" (\"tenant_id\", \"id\") "
            + "ON DELETE SET NULL (\"lead_id\");";

        await Assert
            .That(message)
            .Contains("ON DELETE SET NULL (lead_id)")
            .And.Contains(fixSetNull);

        await pg.ExecuteAsync(fixSetNull);

        var resolved = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            TargetDatabase.PostgreSql,
            pgShared
        );

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();
    }

    [Test]
    public async Task Status_ORM598_gives_actionable_SQL_to_add_or_replace_foreign_key_on_PostgreSql()
    {
        // PostgreSQL: missing FK on Contract, and collection table FK lacking ON DELETE CASCADE under a custom name.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.account (id integer PRIMARY KEY);
            CREATE TABLE app.account_tags (
                account_id integer NOT NULL,
                value text NOT NULL,
                PRIMARY KEY (account_id, value),
                CONSTRAINT fk_tags_acc FOREIGN KEY (account_id) REFERENCES app.account (id)
            );
            CREATE TABLE app.contract (
                id integer PRIMARY KEY,
                account_id integer NOT NULL
            );
            """
        );

        var baseline = await new MigrationRecorder(
            PgDirectory(RemedySchema),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        var status = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            RemedySchema
        );

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).Contains("ORM598");

        var message = string.Join('\n', status.Divergences.Select(x => x.Message));

        const string addContractFk =
            "ALTER TABLE \"app\".\"contract\" ADD CONSTRAINT \"contract_account_id_fkey\" "
            + "FOREIGN KEY (\"account_id\") REFERENCES \"app\".\"account\" (\"id\") ON DELETE CASCADE;";

        const string replaceTagsFk =
            "ALTER TABLE \"app\".\"account_tags\" DROP CONSTRAINT \"fk_tags_acc\", "
            + "ADD CONSTRAINT \"account_tags_account_id_fkey\" "
            + "FOREIGN KEY (\"account_id\") REFERENCES \"app\".\"account\" (\"id\") ON DELETE CASCADE;";

        await Assert.That(message).Contains(addContractFk).And.Contains(replaceTagsFk);

        // Running the exact SQL statements from the ORM598 message resolves the divergence.
        await pg.ExecuteAsync(addContractFk + "\n" + replaceTagsFk);

        var resolved = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            RemedySchema
        );

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();
    }

    [Test]
    public async Task Status_ORM598_gives_actionable_rebuild_instructions_on_Sqlite()
    {
        // SQLite: missing FK on account_tags and NO ACTION FK on contract both give rebuild instructions with names.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "account_tags" (
                account_id INTEGER NOT NULL,
                value TEXT NOT NULL,
                PRIMARY KEY (account_id, value)
            );
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES "app.account" (id)
            );
            """
        );

        var baseline = await new MigrationRecorder(
            SqliteDirectory(RemedySchema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        var status = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            RemedySchema
        );

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).Contains("ORM598");

        var message = string.Join('\n', status.Divergences.Select(x => x.Message));

        const string contractFk =
            "CONSTRAINT \"contract_account_id_fkey\" FOREIGN KEY (\"account_id\") "
            + "REFERENCES \"app.account\" (\"id\") ON DELETE CASCADE";

        const string tagsFk =
            "CONSTRAINT \"account_tags_account_id_fkey\" FOREIGN KEY (\"account_id\") "
            + "REFERENCES \"app.account\" (\"id\") ON DELETE CASCADE";

        await Assert.That(message).Contains(contractFk).And.Contains(tagsFk);
        await AssertSqliteRemedyOrderAsync(message);

        // Rebuilding both tables with the reported clauses resolves the divergence.
        await sq.ExecuteAsync(
            $"""
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "account_tags_new" (
                account_id INTEGER NOT NULL,
                value TEXT NOT NULL,
                PRIMARY KEY (account_id, value),
                {tagsFk}
            );
            INSERT INTO "account_tags_new" SELECT account_id, value FROM "account_tags";
            DROP TABLE "account_tags";
            ALTER TABLE "account_tags_new" RENAME TO "account_tags";
            CREATE TABLE "app.contract_new" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL,
                {contractFk}
            );
            INSERT INTO "app.contract_new" SELECT id, account_id FROM "app.contract";
            DROP TABLE "app.contract";
            ALTER TABLE "app.contract_new" RENAME TO "app.contract";
            PRAGMA foreign_key_check;
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var resolved = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            RemedySchema
        );

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();
    }

    [Test]
    public async Task Status_ORM598_Sqlite_remedy_order_preserves_cascading_children_with_foreign_keys_on()
    {
        const string schema = """
            create module app;
            create entity Account { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                account: Account @when_deleted(delete);
            }
            create entity Invoice {
                id: Int @primary;
                contract: Contract @when_deleted(delete);
            }
            """;

        await using var sq = SqliteAppliedDatabase.Create();

        // Contract has NO ACTION (triggering ORM598), while Invoice refers to Contract with ON DELETE CASCADE.
        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = ON;
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES "app.account" (id)
            );
            CREATE TABLE "app.invoice" (
                id INTEGER NOT NULL PRIMARY KEY,
                contract_id INTEGER NOT NULL REFERENCES "app.contract" (id) ON DELETE CASCADE
            );
            INSERT INTO "app.account" VALUES (1), (2);
            INSERT INTO "app.contract" VALUES (10, 1), (20, 2);
            INSERT INTO "app.invoice" VALUES (100, 10), (101, 10), (200, 20);
            """
        );

        var baseline = await new MigrationRecorder(
            SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        var status = await ReadStatusAsync(SqliteMigrationDatabase.Instance, sq.DataSource, schema);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).Contains("ORM598");

        var message = string.Join('\n', status.Divergences.Select(x => x.Message));

        const string contractFk =
            "CONSTRAINT \"contract_account_id_fkey\" FOREIGN KEY (\"account_id\") "
            + "REFERENCES \"app.account\" (\"id\") ON DELETE CASCADE";

        await Assert.That(message).Contains(contractFk);
        await AssertSqliteRemedyOrderAsync(message);

        await RebuildSqliteContractInOrderAsync(sq.ConnectionString, contractFk);

        // Every cascading child row in Invoice is preserved.
        await Assert
            .That(await sq.DataAsync("app.invoice"))
            .IsEquivalentTo(["10|100", "10|101", "20|200"]);

        var resolved = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            schema
        );

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();

        // Deleting Account(1) now cascades through Contract(10) to Invoice(100, 101).
        await sq.ExecuteAsync(
            "PRAGMA foreign_keys = ON; DELETE FROM \"app.account\" WHERE id = 1;"
        );

        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["2|20"]);
        await Assert.That(await sq.DataAsync("app.invoice")).IsEquivalentTo(["20|200"]);
    }

    [Test]
    public async Task Sqlite_lookup_reports_unsupported_message_for_column_scoped_SET_NULL_without_throwing()
    {
        const string pgShared = """
            create module app;
            create entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }
            create entity Contract {
                id: Int @primary;
                tenant_id: Int;
                lead: Lead? by (tenant_id shared, id) @when_deleted(null);
            }
            """;

        var directory = PgDirectory(pgShared, target: TargetDatabase.PostgreSql);

        var contractTable = directory
            .TablesAfter([.. directory.InFileOrder.Migrations.Select(x => x.File.Name)])
            .Single(x => x.Table.Name == "contract");

        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.lead" (id INTEGER NOT NULL PRIMARY KEY, tenant_id INTEGER NOT NULL);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                tenant_id INTEGER NOT NULL,
                lead_id INTEGER
            );
            """
        );

        await using var session = await sq.DataSource.OpenAsync();
        var lookup = new SqliteTableLookup(session);

        var findings = await lookup.ForeignKeysOfAsync(contractTable, default);

        await Assert
            .That(findings.Mismatched.Single())
            .Contains("SQLite does not support column-scoped ON DELETE SET NULL (\"lead_id\")");
    }

    [Test]
    public async Task Delete_data_statement_in_migration_cascades_on_PostgreSql_and_refuses_orphans_on_Sqlite()
    {
        const string initial = """
            create module app;
            create entity Account { id: Int @primary; }
            create entity Lead { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                account: Account @when_deleted(delete);
                lead: Lead? @when_deleted(null);
            }
            """;

        const string deleteParents = """
            module app;
            delete Account a where a.id == 1;
            delete Lead l where l.id == 20;
            """;

        // PostgreSQL: foreign keys stay active during migration data statements, so ON DELETE CASCADE / SET NULL act.
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        await Assert.That((await pgApplier.ApplyAsync(PgDirectory(initial))).Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            INSERT INTO app.account VALUES (1), (2);
            INSERT INTO app.lead VALUES (10), (20);
            INSERT INTO app.contract VALUES (100, 1, 10), (101, 2, 20);
            """
        );

        var pgDelete = await pgApplier.ApplyAsync(PgDirectory(initial, deleteParents));

        await Assert.That(pgDelete.Refusal).IsNull();

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT id || ':' || account_id || ':' || coalesce(lead_id::text, '-') FROM app.contract ORDER BY id"
                )
            )
            .IsEquivalentTo(["101:2:-"]);

        // SQLite: migrations run with PRAGMA foreign_keys = OFF, so @when_deleted does not act on a migration delete
        // and the pre-commit foreign key check refuses the orphaned child rows (ORM244), rolling back cleanly.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(initial);

        await sq.ExecuteAsync(
            """
            INSERT INTO "app.account" VALUES (1), (2);
            INSERT INTO "app.lead" VALUES (10), (20);
            INSERT INTO "app.contract" VALUES (100, 1, 10), (101, 2, 20);
            """
        );

        var sqDelete = await sq.ApplyAsync(initial, deleteParents);

        await Assert.That(sqDelete.Refusal?.Code).IsEqualTo("ORM244");

        // Deleting Lead alone also refuses with ORM244 because ON DELETE SET NULL does not act while foreign_keys = OFF.
        const string deleteLeadOnly = """
            module app;
            delete Lead l where l.id == 20;
            """;

        var sqDeleteLead = await sq.ApplyAsync(initial, deleteLeadOnly);

        await Assert.That(sqDeleteLead.Refusal?.Code).IsEqualTo("ORM244");

        await Assert
            .That(await sq.DataAsync("app.contract"))
            .IsEquivalentTo(["1|100|10", "2|101|20"]);

        // Handling children explicitly before deleting parents in the migration succeeds on SQLite.
        const string deleteExplicit = """
            module app;
            delete Contract c where c.account.id == 1;
            update Contract c where c.lead.id == 20 set { c.lead = null }
            delete Account a where a.id == 1;
            delete Lead l where l.id == 20;
            """;

        await sq.AppliesAsync(initial, deleteExplicit);
        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["2|101|NULL"]);
    }

    [Test]
    public async Task Sqlite_adopted_SET_NULL_can_be_replaced_when_migration_declares_delete_and_refuses_unrelated_rebuild()
    {
        const string withoutRule = """
            create module app;
            create entity Lead { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                code: String;
                lead: Lead?;
            }
            """;

        const string unrelatedRebuild = """
            module app;
            alter entity Contract { add unique(code); }
            """;

        const string declareDelete = """
            module app;
            alter entity Contract {
                alter lead: Lead? @when_deleted(delete);
            }
            """;

        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.lead" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                code TEXT NOT NULL,
                lead_id INTEGER REFERENCES "app.lead" (id) ON DELETE SET NULL
            );
            INSERT INTO "app.lead" VALUES (1), (2);
            INSERT INTO "app.contract" VALUES (10, 'c1', 1), (11, 'c2', 2);
            """
        );

        var baseline = await new MigrationRecorder(
            SqliteDirectory(withoutRule),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        // An unrelated rebuild that does not declare a delete rule for lead still refuses with ORM249 so the adopted
        // ON DELETE SET NULL is never silently lost.
        var refused = await new MigrationApplier(
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).ApplyAsync(SqliteDirectory(withoutRule, unrelatedRebuild));

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM249");

        // A migration that explicitly declares @when_deleted(delete) for lead replaces the adopted SET NULL cleanly.
        var replaced = await new MigrationApplier(
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).ApplyAsync(SqliteDirectory(withoutRule, declareDelete));

        await Assert.That(replaced.Refusal).IsNull();

        await Assert
            .That(await sq.DataAsync("app.contract"))
            .IsEquivalentTo(["'c1'|10|1", "'c2'|11|2"]);

        // ON DELETE CASCADE is now active in SQLite.
        await sq.ExecuteAsync("DELETE FROM \"app.lead\" WHERE id = 1;");
        await Assert.That(await sq.DataAsync("app.contract")).IsEquivalentTo(["'c2'|11|2"]);

        var status = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            withoutRule,
            declareDelete
        );

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task Sqlite_declaring_rule_for_one_key_still_refuses_rebuild_when_another_key_has_adopted_rule()
    {
        const string withoutRules = """
            create module app;
            create entity Account { id: Int @primary; }
            create entity Lead { id: Int @primary; }
            create entity Contract {
                id: Int @primary;
                account: Account;
                lead: Lead?;
            }
            """;

        const string declareLeadOnly = """
            module app;
            alter entity Contract {
                alter lead: Lead? @when_deleted(delete);
            }
            """;

        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.lead" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES "app.account" (id) ON DELETE CASCADE,
                lead_id INTEGER REFERENCES "app.lead" (id) ON DELETE SET NULL
            );
            """
        );

        var baseline = await new MigrationRecorder(
            SqliteDirectory(withoutRules),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        // Changing lead's rule must not silently discard the undeclared ON DELETE CASCADE on account.
        var refused = await new MigrationApplier(
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).ApplyAsync(SqliteDirectory(withoutRules, declareLeadOnly));

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM249");
    }

    private static async Task AssertSqliteRemedyOrderAsync(string message)
    {
        var offAt = message.IndexOf("PRAGMA foreign_keys = OFF", StringComparison.Ordinal);
        var beginAt = message.IndexOf("BEGIN", StringComparison.Ordinal);
        var checkAt = message.IndexOf("PRAGMA foreign_key_check", StringComparison.Ordinal);
        var commitAt = message.IndexOf("COMMIT", StringComparison.Ordinal);
        var onAt = message.IndexOf("PRAGMA foreign_keys = ON", StringComparison.Ordinal);

        await Assert.That(offAt).IsGreaterThanOrEqualTo(0);
        await Assert.That(beginAt).IsGreaterThan(offAt);
        await Assert.That(checkAt).IsGreaterThan(beginAt);
        await Assert.That(commitAt).IsGreaterThan(checkAt);
        await Assert.That(onAt).IsGreaterThan(commitAt);
    }

    private static async Task RebuildSqliteContractInOrderAsync(
        string connectionString,
        string contractFk
    )
    {
        // Execute on a single connection with foreign_keys ON at the start, following the exact order from the message.
        await using var connection = new SqliteConnection(connectionString + ";Pooling=False");

        await connection.OpenAsync();
        await ExecuteSqliteStepAsync(connection, "PRAGMA foreign_keys = ON;");

        await Assert
            .That(await QuerySqliteLongAsync(connection, "PRAGMA foreign_keys;"))
            .IsEqualTo(1L);

        await ExecuteSqliteStepAsync(connection, "PRAGMA foreign_keys = OFF;");

        await ExecuteSqliteStepAsync(
            connection,
            $"""
            BEGIN;
            CREATE TABLE "app.contract_new" (
                id INTEGER NOT NULL PRIMARY KEY,
                account_id INTEGER NOT NULL,
                {contractFk}
            );
            INSERT INTO "app.contract_new" SELECT id, account_id FROM "app.contract";
            DROP TABLE "app.contract";
            ALTER TABLE "app.contract_new" RENAME TO "app.contract";
            """
        );

        await Assert
            .That(
                await QuerySqliteLongAsync(
                    connection,
                    "SELECT count(*) FROM pragma_foreign_key_check;"
                )
            )
            .IsEqualTo(0L);

        await ExecuteSqliteStepAsync(connection, "COMMIT;");
        await ExecuteSqliteStepAsync(connection, "PRAGMA foreign_keys = ON;");

        await Assert
            .That(await QuerySqliteLongAsync(connection, "PRAGMA foreign_keys;"))
            .IsEqualTo(1L);
    }

    private static async Task ExecuteSqliteStepAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> QuerySqliteLongAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static PreparedDirectory PgDirectory(params string[] texts) =>
        PgDirectory(texts, target: null);

    private static PreparedDirectory PgDirectory(string text, TargetDatabase? target) =>
        PgDirectory([text], target);

    private static PreparedDirectory PgDirectory(
        IReadOnlyList<string> texts,
        TargetDatabase? target
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts), target: target);

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, PostgreSqlMigrationDatabase.Instance);
    }

    private static PreparedDirectory SqliteDirectory(params string[] texts) =>
        LanguageMigrations.SqliteDirectory(texts);

    private static Task<MigrationStatus> ReadStatusAsync(
        IMigrationDatabase database,
        Abstractions.Providers.IDataSource dataSource,
        params string[] texts
    ) => ReadStatusAsync(database, dataSource, target: null, texts);

    private static async Task<MigrationStatus> ReadStatusAsync(
        IMigrationDatabase database,
        Abstractions.Providers.IDataSource dataSource,
        TargetDatabase? target,
        params string[] texts
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts), target: target);

        var reader = new MigrationStatusReader(reading.Directory!, database)
        {
            Target = target ?? TargetDatabase.Every,
        };

        return await reader.ReadAsync(dataSource, project: null);
    }
}
