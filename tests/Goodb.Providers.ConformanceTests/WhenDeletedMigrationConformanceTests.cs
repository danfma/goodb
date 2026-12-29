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
            alter entity Account { add @unique(code); }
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
            create @unique(tenant_id, id) entity Lead { id: Int @primary; tenant_id: Int; }
            create entity Contract {
                id: Int @primary;
                tenant_id: Int;
                lead: Lead(tenant_id: tenant_id)? @when_deleted(null);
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

        await Assert
            .That(string.Join('\n', status.Divergences.Select(x => x.Message)))
            .Contains("ON DELETE SET NULL (lead_id)");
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
