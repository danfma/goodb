using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 082: migrations, backfills, status/apply/baseline, collection tables, and failure rollback for
/// <c>force: true</c>, run on a real PostgreSQL as a table owner without <c>SUPERUSER</c> or <c>BYPASSRLS</c>.
/// </summary>
public sealed class ForcePolicyMigrationConformanceTests
{
    private const string North = "11111111-1111-1111-1111-111111111111";

    private const string South = "22222222-2222-2222-2222-222222222222";

    private const string ForcedWithCollection = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id, force: true)
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          label: String?;
          note: String?;
          tags: Set<String>(table: "venue_tags");
        }
        """;

    private const string UnforcedWithCollection = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id)
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          tags: Set<String>(table: "venue_tags");
        }
        """;

    private const string UnforcedWithNote = """
        create module app;
        create session tenant_id: Uuid;
        create @postgres::policy(tenant_id == session::tenant_id)
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          label: String?;
          note: String?;
        }
        """;

    [Test]
    public async Task Backfill_and_data_statements_reach_every_row_and_keep_table_forced_also_after_failure()
    {
        await using var owner = await CreateOwnerAsync();

        var initial = LanguageMigrations.Directory(ForcedWithCollection);
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var first = await applier.ApplyAsync(initial);

        await Assert.That(first.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();
        await Assert.That(await owner.IsForcedAsync("app", "venue_tags")).IsTrue();

        await SeedVenuesAsSuperuserAsync(owner);

        // Before backfill, owner without tenant sees zero rows on both forced table and collection table.
        await Assert
            .That(await owner.OwnerQueryAsync("SELECT id::text FROM app.venue ORDER BY id"))
            .IsEmpty();

        await Assert
            .That(
                await owner.OwnerQueryAsync(
                    "SELECT venue_id::text FROM app.venue_tags ORDER BY venue_id"
                )
            )
            .IsEmpty();

        // Owner with tenant sees only its own rows.
        await Assert.That(await owner.SeenByOwnerAsync("app.venue", North)).IsEqualTo("1");

        await Assert.That(await owner.SeenByOwnerAsync("app.venue", South)).IsEqualTo("2");

        // Failure in the middle of a migration with a backfill rolls back and leaves FORCE intact.
        var failing = LanguageMigrations.Directory(
            ForcedWithCollection,
            """
            module app;
            alter entity Venue { alter label: String = "backfilled"; }
            postgres::sql { SELECT 1 / 0; }
            """
        );

        var failed = await applier.ApplyAsync(failing);

        await Assert.That(failed.Refusal).IsNotNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

        var labelsAfterFail = await owner.Superuser.RowsAsync(
            "SELECT coalesce(label, 'NULL') FROM app.venue ORDER BY id"
        );

        await Assert.That(labelsAfterFail).IsEquivalentTo(["NULL", "NULL"]);

        // Backfills (RequireColumn fill, FillColumn), update/insert/delete on the forced table, and an update on
        // another table reading the forced table via a reference all reach BOTH tenants.
        var backfill = LanguageMigrations.Directory(
            ForcedWithCollection,
            $$"""
            module app;
            create entity Audit { id: Int @primary; venue: Venue; synced: Bool @default(false); }
            alter entity Venue {
              alter label: String = "backfilled";
              alter note: String? = "filled";
            }
            update Venue v where v.score == 0 set { v.score = 10 }
            insert Venue v { v.id = 3 v.tenant_id = "{{North}}" v.score = 20 v.label = "temp" v.note = "temp" }
            delete Venue v where v.id == 3;
            insert Audit a { a.id = 1 a.venue = 1 }
            insert Audit a { a.id = 2 a.venue = 2 }
            update Audit a where a.venue.score == 10 set { a.synced = true }
            """
        );

        var applied = await applier.ApplyAsync(backfill);

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Notes).IsEmpty();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();
        await Assert.That(await owner.IsForcedAsync("app", "venue_tags")).IsTrue();

        var rows = await owner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || label || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert
            .That(rows)
            .IsEquivalentTo(["1:10:backfilled:filled", "2:10:backfilled:filled"]);

        var audits = await owner.Superuser.RowsAsync(
            "SELECT id || ':' || synced::text FROM app.audit ORDER BY id"
        );

        await Assert.That(audits).IsEquivalentTo(["1:true", "2:true"]);
    }

    [Test]
    public async Task Sql_block_over_forced_table_fails_loudly_and_concurrent_index_without_transaction_succeeds()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection));

        await Assert.That(init.Refusal).IsNull();
        await SeedVenuesAsSuperuserAsync(owner);

        // A raw sql block querying or updating the forced table fails loudly (42501) because SET LOCAL row_security = off.
        var silentTrap = LanguageMigrations.Directory(
            ForcedWithCollection,
            "module app; postgres::sql { UPDATE app.venue SET score = 99; }"
        );

        var trapReport = await applier.ApplyAsync(silentTrap);

        await Assert.That(trapReport.Refusal).IsNotNull();
        await Assert.That(trapReport.Refusal!.Message).Contains("row-level security policy");

        // A first sql block that sets row_security = on cannot disable the guard for a following sql block.
        var afterOverride = LanguageMigrations.Directory(
            ForcedWithCollection,
            """
            module app;
            postgres::sql { SET LOCAL row_security = on; }
            postgres::sql { UPDATE app.venue SET score = 99; }
            """
        );

        var secondTrap = await applier.ApplyAsync(afterOverride);

        await Assert.That(secondTrap.Refusal).IsNotNull();
        await Assert.That(secondTrap.Refusal!.Message).Contains("row-level security policy");

        // A without-transaction migration creating an index concurrently over the forced table still succeeds.
        var concurrent = LanguageMigrations.Directory(
            ForcedWithCollection,
            "without transaction; postgres::sql { CREATE INDEX CONCURRENTLY idx_venue_score ON app.venue (score); }"
        );

        var indexReport = await applier.ApplyAsync(concurrent);

        await Assert.That(indexReport.Refusal).IsNull();

        var indexes = await owner.Superuser.RowsAsync(
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'app' AND tablename = 'venue' AND indexname = 'idx_venue_score'"
        );

        await Assert.That(indexes).IsEquivalentTo(["idx_venue_score"]);
    }

    [Test]
    public async Task Gaining_and_losing_force_keeps_policy_oid_updates_collection_table_and_enforces_allow_destructive()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var first = await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithCollection));

        await Assert.That(first.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await owner.IsForcedAsync("app", "venue_tags")).IsFalse();

        var oidBefore = await owner.PolicyOidAsync("app", "venue", "venue_policy");
        var tagsOidBefore = await owner.PolicyOidAsync("app", "venue_tags", "venue_tags_policy");

        // Gaining force: true applies without --allow-destructive and does NOT recreate the policy.
        const string gainForce = """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id);
              add @postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """;

        var gained = await applier.ApplyAsync(
            LanguageMigrations.Directory(UnforcedWithCollection, gainForce),
            allowDestructive: false
        );

        await Assert.That(gained.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();
        await Assert.That(await owner.IsForcedAsync("app", "venue_tags")).IsTrue();

        await Assert
            .That(await owner.PolicyOidAsync("app", "venue", "venue_policy"))
            .IsEqualTo(oidBefore);

        await Assert
            .That(await owner.PolicyOidAsync("app", "venue_tags", "venue_tags_policy"))
            .IsEqualTo(tagsOidBefore);

        // Losing force: true requires --allow-destructive and also does NOT recreate the policy.
        const string loseForce = """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id, force: true);
              add @postgres::policy(tenant_id == session::tenant_id);
            }
            """;

        var refusedWithoutFlag = await applier.ApplyAsync(
            LanguageMigrations.Directory(UnforcedWithCollection, gainForce, loseForce),
            allowDestructive: false
        );

        await Assert.That(refusedWithoutFlag.Refusal?.Code).IsEqualTo("ORM245");
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

        var lost = await applier.ApplyAsync(
            LanguageMigrations.Directory(UnforcedWithCollection, gainForce, loseForce),
            allowDestructive: true
        );

        await Assert.That(lost.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await owner.IsForcedAsync("app", "venue_tags")).IsFalse();

        await Assert
            .That(await owner.PolicyOidAsync("app", "venue", "venue_policy"))
            .IsEqualTo(oidBefore);

        await Assert
            .That(await owner.PolicyOidAsync("app", "venue_tags", "venue_tags_policy"))
            .IsEqualTo(tagsOidBefore);
    }

    [Test]
    public async Task Status_apply_and_baseline_report_missing_FORCE_as_ORM554_and_leave_undeclared_FORCE_untouched()
    {
        await using var owner = await CreateOwnerAsync();
        var directory = LanguageMigrations.Directory(ForcedWithCollection);
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var applied = await applier.ApplyAsync(directory);

        await Assert.That(applied.Refusal).IsNull();

        // Removing FORCE by hand on the main table is caught by status (ORM554).
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;");

        var reader = new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        var diverged = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(diverged.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);

        await Assert
            .That(diverged.Divergences.Single().Message)
            .Contains("FORCE ROW LEVEL SECURITY");

        // Restoring FORCE clears the main table; removing FORCE on the collection table is also caught as ORM554.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_tags NO FORCE ROW LEVEL SECURITY;");

        var divergedItems = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(divergedItems.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(divergedItems.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);
        await Assert.That(divergedItems.Divergences.Single().Message).Contains("venue_tags");

        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_tags FORCE ROW LEVEL SECURITY;");

        var clean = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(clean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(clean.Divergences).IsEmpty();
    }

    [Test]
    public async Task Status_names_each_collection_table_whose_FORCE_was_removed_while_owner_stays_forced()
    {
        const string schema = """
            create module app;
            create session tenant_id: Uuid;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              tags: Set<String>(table: "venue_tags");
              notes: List<String>(table: "venue_notes");
            }
            """;

        await using var owner = await CreateOwnerAsync();
        var directory = LanguageMigrations.Directory(schema);
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var applied = await applier.ApplyAsync(directory);

        await Assert.That(applied.Refusal).IsNull();

        // Remove FORCE on both collection tables by hand while the owner table keeps FORCE.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_tags NO FORCE ROW LEVEL SECURITY;");
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_notes NO FORCE ROW LEVEL SECURITY;");

        var reader = new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        var bothOff = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(bothOff.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(bothOff.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);

        var message = bothOff.Divergences.Single().Message;

        await Assert
            .That(message)
            .Contains("\"app\".\"venue_tags\"")
            .And.Contains("\"app\".\"venue_notes\"")
            .And.DoesNotContain("\"app\".\"venue\" does not force");

        // Restoring one leaves the other named.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_tags FORCE ROW LEVEL SECURITY;");

        var oneOff = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(oneOff.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(oneOff.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM554"]);

        await Assert
            .That(oneOff.Divergences.Single().Message)
            .Contains("\"app\".\"venue_notes\"")
            .And.DoesNotContain("\"app\".\"venue_tags\"");

        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue_notes FORCE ROW LEVEL SECURITY;");

        var clean = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(clean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(clean.Divergences).IsEmpty();
    }

    [Test]
    public async Task Undeclared_FORCE_in_database_is_not_touched_or_removed_and_baseline_notes_missing_FORCE()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithCollection));

        // Manually force a table that the schema does not declare as forced.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var reader = new MigrationStatusReader(
            LanguageMigrations.Directory(UnforcedWithCollection).Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        var status = await reader.ReadAsync(owner.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();

        await Assert
            .That(
                status.Warnings.Any(x =>
                    x.Contains("FORCE ROW LEVEL SECURITY", StringComparison.Ordinal)
                )
            )
            .IsTrue();

        // A later migration must NOT remove the undeclared FORCE.
        var next = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                UnforcedWithCollection,
                "module app; alter entity Venue { add extra: Int?; }"
            )
        );

        await Assert.That(next.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

        // Baseline on a fresh DB whose table has ENABLE + policy without FORCE reports missing FORCE in notes.
        await using var baselineDb = await CreateOwnerAsync();

        await baselineDb.ExecuteAsOwnerAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.venue (id integer PRIMARY KEY, tenant_id uuid NOT NULL, score integer NOT NULL, label text, note text);
            CREATE TABLE app.venue_tags (venue_id integer NOT NULL REFERENCES app.venue(id) ON DELETE CASCADE, value text NOT NULL, PRIMARY KEY (venue_id, value));
            ALTER TABLE app.venue ENABLE ROW LEVEL SECURITY;
            ALTER TABLE app.venue_tags ENABLE ROW LEVEL SECURITY;
            """
        );

        var recorder = new MigrationRecorder(
            LanguageMigrations.Directory(ForcedWithCollection),
            baselineDb.DataSource,
            AppliedDatabase.ToolVersion
        );

        var baselined = await recorder.BaselineAsync();

        await Assert.That(baselined.Refusal).IsNull();

        await Assert
            .That(
                baselined.Notes.Any(x =>
                    x.Contains("FORCE ROW LEVEL SECURITY", StringComparison.Ordinal)
                )
            )
            .IsTrue();
    }

    [Test]
    public async Task Foreign_keys_and_unique_keys_see_every_row_as_non_superuser_owner_on_forced_tables()
    {
        const string schema = """
            create module app;
            create session tenant_id: Uuid;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            @unique(code)
            entity Parent {
              id: Int @primary;
              tenant_id: Uuid;
              code: String;
            }
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Child {
              id: Int @primary;
              tenant_id: Uuid;
              parent: Parent;
            }
            """;

        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var applied = await applier.ApplyAsync(LanguageMigrations.Directory(schema));

        await Assert.That(applied.Refusal).IsNull();

        await owner.ExecuteAsOwnerWithTenantAsync(
            North,
            $"INSERT INTO app.parent (id, tenant_id, code) VALUES (1, '{North}', 'ALPHA');"
        );

        // Unique constraint sees North's 'ALPHA' even when South cannot read North's row.
        var dup = await Assert
            .That(async () =>
                await owner.ExecuteAsOwnerWithTenantAsync(
                    South,
                    $"INSERT INTO app.parent (id, tenant_id, code) VALUES (2, '{South}', 'ALPHA');"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(dup!.SqlState).IsEqualTo("23505");

        // Foreign key sees North's parent id=1 even from South's session (FK checks bypass RLS).
        await owner.ExecuteAsOwnerWithTenantAsync(
            South,
            $"INSERT INTO app.child (id, tenant_id, parent_id) VALUES (10, '{South}', 1);"
        );

        // Foreign key still rejects a nonexistent parent id.
        var missingFk = await Assert
            .That(async () =>
                await owner.ExecuteAsOwnerWithTenantAsync(
                    South,
                    $"INSERT INTO app.child (id, tenant_id, parent_id) VALUES (11, '{South}', 999);"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(missingFk!.SqlState).IsEqualTo("23503");
    }

    [Test]
    public async Task Undeclared_FORCE_in_database_fails_loudly_on_data_statement_fill_and_sql_block_in_apply_and_script()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));

        await Assert.That(init.Refusal).IsNull();

        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            """
        );

        // Manually enable FORCE on a table whose schema declares no force: true anywhere in the project.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var updateReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                UnforcedWithNote,
                "module app; update Venue v where v.score == 0 set { v.score = 10 }"
            )
        );

        await Assert.That(updateReport.Refusal).IsNotNull();
        await Assert.That(updateReport.Refusal!.Message).Contains("row-level security policy");

        var deleteReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                UnforcedWithNote,
                "module app; delete Venue v where v.id == 1;"
            )
        );

        await Assert.That(deleteReport.Refusal).IsNotNull();
        await Assert.That(deleteReport.Refusal!.Message).Contains("row-level security policy");

        var fillReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                UnforcedWithNote,
                "module app; alter entity Venue { alter note: String? = \"filled\"; }"
            )
        );

        await Assert.That(fillReport.Refusal).IsNotNull();
        await Assert.That(fillReport.Refusal!.Message).Contains("row-level security policy");

        var sqlReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                UnforcedWithNote,
                "module app; postgres::sql { UPDATE app.venue SET score = 99; }"
            )
        );

        await Assert.That(sqlReport.Refusal).IsNotNull();
        await Assert.That(sqlReport.Refusal!.Message).Contains("row-level security policy");

        // Script run via psql must fail loudly with the same error.
        var updateScript = MigrationScript
            .Write(
                LanguageMigrations
                    .Directory(
                        UnforcedWithNote,
                        "module app; update Venue v where v.score == 0 set { v.score = 10 }"
                    )
                    .Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        var updateErrors = await owner.Superuser.RunWithPsqlAsync(
            updateScript,
            role: owner.Role,
            stopsAtAnError: true
        );

        await Assert.That(updateErrors).Contains("row-level security policy");

        var sqlScript = MigrationScript
            .Write(
                LanguageMigrations
                    .Directory(
                        UnforcedWithNote,
                        "module app; postgres::sql { UPDATE app.venue SET score = 99; }"
                    )
                    .Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        var sqlErrors = await owner.Superuser.RunWithPsqlAsync(
            sqlScript,
            role: owner.Role,
            stopsAtAnError: true
        );

        await Assert.That(sqlErrors).Contains("row-level security policy");

        var fillScript = MigrationScript
            .Write(
                LanguageMigrations
                    .Directory(
                        UnforcedWithNote,
                        "module app; alter entity Venue { alter note: String? = \"filled\"; }"
                    )
                    .Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        var fillErrors = await owner.Superuser.RunWithPsqlAsync(
            fillScript,
            role: owner.Role,
            stopsAtAnError: true
        );

        await Assert.That(fillErrors).Contains("row-level security policy");
    }

    [Test]
    public async Task Table_that_became_external_while_still_forced_fails_loudly_on_data_statement_and_sql_block()
    {
        const string initial = """
            create module app;
            create session tenant_id: Uuid;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              label: String?;
              note: String?;
            }
            """;

        const string makeExternal = """
            module app;
            external entity Venue {
              id: Int @primary;
              tenant_id: Uuid;
              score: Int;
              label: String?;
              note: String?;
            }
            create entity Audit {
              id: Int @primary;
              venue: Venue;
              synced: Bool @default(false);
            }
            """;

        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var setup = await applier.ApplyAsync(LanguageMigrations.Directory(initial, makeExternal));

        await Assert.That(setup.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            INSERT INTO app.audit (id, venue_id, synced) VALUES (1, 1, false), (2, 2, false);
            """
        );

        var sqlReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                initial,
                makeExternal,
                "module app; postgres::sql { UPDATE app.venue SET score = 99; }"
            )
        );

        await Assert.That(sqlReport.Refusal).IsNotNull();
        await Assert.That(sqlReport.Refusal!.Message).Contains("row-level security policy");

        var dataReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                initial,
                makeExternal,
                "module app; update Audit a where a.venue.score == 0 set { a.synced = true }"
            )
        );

        await Assert.That(dataReport.Refusal).IsNotNull();
        await Assert.That(dataReport.Refusal!.Message).Contains("row-level security policy");
    }

    [Test]
    public async Task Owner_without_FORCE_sees_no_difference_on_data_statement_fill_and_sql_block()
    {
        const string work = """
            module app;
            alter entity Venue {
              alter label: String = "backfilled";
              alter note: String? = "filled";
            }
            update Venue v where v.score == 0 set { v.score = 10 }
            delete Venue v where v.id == 2;
            postgres::sql { UPDATE app.venue SET score = score + 5; }
            """;

        await using var appliedOwner = await CreateOwnerAsync();
        var applier = new MigrationApplier(appliedOwner.DataSource, AppliedDatabase.ToolVersion);

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));

        await Assert.That(init.Refusal).IsNull();

        await appliedOwner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            """
        );

        var applied = await applier.ApplyAsync(
            LanguageMigrations.Directory(UnforcedWithNote, work)
        );

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2, 1]);

        var appliedRows = await appliedOwner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || label || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(appliedRows).IsEquivalentTo(["1:15:backfilled:filled"]);

        // Same via migration script in psql as the non-superuser owner.
        await using var scriptedOwner = await CreateOwnerAsync();

        var scriptApplier = new MigrationApplier(
            scriptedOwner.DataSource,
            AppliedDatabase.ToolVersion
        );

        await scriptApplier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));

        await scriptedOwner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            """
        );

        var script = MigrationScript
            .Write(
                LanguageMigrations.Directory(UnforcedWithNote, work).Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        var errors = await scriptedOwner.Superuser.RunWithPsqlAsync(
            script,
            role: scriptedOwner.Role,
            stopsAtAnError: true
        );

        await Assert.That(errors).IsEqualTo(string.Empty);

        var scriptedRows = await scriptedOwner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || label || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(scriptedRows).IsEquivalentTo(["1:15:backfilled:filled"]);
    }

    [Test]
    public async Task Fill_data_statement_and_foreign_key_preserve_FORCE_state_when_off_or_mixed_in_apply_and_script()
    {
        const string twoForced = """
            create module app;
            create session tenant_id: Uuid;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Region {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              code: String;
            }
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              region: Region;
              score: Int;
              note: String?;
            }
            """;

        const string change = """
            module app;
            create @postgres::policy(tenant_id == session::tenant_id, force: true)
            entity Audit {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              venue: Venue;
              region: Region;
            }
            alter entity Venue { alter note: String? = "filled"; }
            update Venue v where v.score == 0 && v.region.code != "" set { v.score = 10 }
            """;

        // 1. Apply: Venue has FORCE off by hand, Region keeps FORCE on. Both the Audit->Venue FK and the update
        //    touch two forced tables in one ForceRowSecuritySql.Wrap block with mixed relforcerowsecurity states.
        await using var appliedOwner = await CreateOwnerAsync();
        var applier = new MigrationApplier(appliedOwner.DataSource, AppliedDatabase.ToolVersion);

        await applier.ApplyAsync(LanguageMigrations.Directory(twoForced));

        await appliedOwner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.region (id, tenant_id, code) VALUES
              (1, '{North}', 'N'),
              (2, '{South}', 'S');
            INSERT INTO app.venue (id, tenant_id, region_id, score, note) VALUES
              (1, '{North}', 1, 0, NULL),
              (2, '{South}', 2, 0, NULL);
            """
        );

        await appliedOwner.ExecuteAsOwnerAsync(
            "ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;"
        );

        var applied = await applier.ApplyAsync(LanguageMigrations.Directory(twoForced, change));

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2]);
        await Assert.That(await appliedOwner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await appliedOwner.IsForcedAsync("app", "region")).IsTrue();
        await Assert.That(await appliedOwner.IsForcedAsync("app", "audit")).IsTrue();

        var appliedRows = await appliedOwner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(appliedRows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);

        // 2. Script via psql: same mixed state must remain preserved.
        await using var scriptedOwner = await CreateOwnerAsync();

        var scriptApplier = new MigrationApplier(
            scriptedOwner.DataSource,
            AppliedDatabase.ToolVersion
        );

        await scriptApplier.ApplyAsync(LanguageMigrations.Directory(twoForced));

        await scriptedOwner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.region (id, tenant_id, code) VALUES
              (1, '{North}', 'N'),
              (2, '{South}', 'S');
            INSERT INTO app.venue (id, tenant_id, region_id, score, note) VALUES
              (1, '{North}', 1, 0, NULL),
              (2, '{South}', 2, 0, NULL);
            """
        );

        await scriptedOwner.ExecuteAsOwnerAsync(
            "ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;"
        );

        var script = MigrationScript
            .Write(
                LanguageMigrations.Directory(twoForced, change).Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        var errors = await scriptedOwner.Superuser.RunWithPsqlAsync(
            script,
            role: scriptedOwner.Role,
            stopsAtAnError: true
        );

        await Assert.That(errors).IsEqualTo(string.Empty);
        await Assert.That(await scriptedOwner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await scriptedOwner.IsForcedAsync("app", "region")).IsTrue();
        await Assert.That(await scriptedOwner.IsForcedAsync("app", "audit")).IsTrue();

        var scriptedRows = await scriptedOwner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(scriptedRows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);

        // 3. Baseline over an existing database without FORCE: status reports ORM554, and fill + FK keep FORCE off.
        await using var baselinedOwner = await CreateOwnerAsync();

        await baselinedOwner.ExecuteAsOwnerAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.region (id integer PRIMARY KEY, tenant_id uuid NOT NULL, code text NOT NULL);
            CREATE TABLE app.venue (id integer PRIMARY KEY, tenant_id uuid NOT NULL, region_id integer NOT NULL REFERENCES app.region(id), score integer NOT NULL, note text);
            ALTER TABLE app.region ENABLE ROW LEVEL SECURITY;
            ALTER TABLE app.venue ENABLE ROW LEVEL SECURITY;
            """
        );

        await baselinedOwner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.region (id, tenant_id, code) VALUES
              (1, '{North}', 'N'),
              (2, '{South}', 'S');
            INSERT INTO app.venue (id, tenant_id, region_id, score, note) VALUES
              (1, '{North}', 1, 0, NULL),
              (2, '{South}', 2, 0, NULL);
            """
        );

        var baselineDir = LanguageMigrations.Directory(twoForced);

        var recorder = new MigrationRecorder(
            baselineDir,
            baselinedOwner.DataSource,
            AppliedDatabase.ToolVersion
        );

        var baselined = await recorder.BaselineAsync();

        await Assert.That(baselined.Refusal).IsNull();

        var baselineStatus = await new MigrationStatusReader(
            baselineDir.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(baselinedOwner.DataSource, project: null);

        await Assert.That(baselineStatus.Standing).IsEqualTo(Standing.Diverged);

        await Assert.That(baselineStatus.Divergences.Select(x => x.Code)).Contains("ORM554");

        var afterBaseline = await new MigrationApplier(
            baselinedOwner.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(twoForced, change));

        await Assert.That(afterBaseline.Refusal).IsNull();
        await Assert.That(await baselinedOwner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await baselinedOwner.IsForcedAsync("app", "region")).IsFalse();
    }

    [Test]
    public async Task Role_with_BYPASSRLS_and_grants_without_ownership_runs_fill_data_and_fk_in_apply_and_script()
    {
        const string change = """
            module app;
            create entity Audit {
              id: Int @primary;
              venue: Venue;
            }
            alter entity Venue { alter note: String? = "filled"; }
            update Venue v where v.score == 0 set { v.score = 10 }
            """;

        // 1. Apply as a non-owner role with BYPASSRLS + grants while app.venue has FORCE = true.
        await using var owner = await CreateOwnerAsync();
        var ownerApplier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        await ownerApplier.ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection));
        await SeedVenuesAsSuperuserAsync(owner);

        var (migratorRole, migratorDataSource) = await CreateBypassRlsMigratorAsync(owner);

        await using (migratorDataSource)
        {
            var migratorApplier = new MigrationApplier(
                migratorDataSource,
                AppliedDatabase.ToolVersion
            );

            var applied = await migratorApplier.ApplyAsync(
                LanguageMigrations.Directory(ForcedWithCollection, change)
            );

            await Assert.That(applied.Refusal).IsNull();
            await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2]);
            await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

            var rows = await owner.Superuser.RowsAsync(
                "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
            );

            await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
        }

        // 2. Script via psql as the same kind of BYPASSRLS non-owner role.
        await using var scriptOwner = await CreateOwnerAsync();

        var scriptOwnerApplier = new MigrationApplier(
            scriptOwner.DataSource,
            AppliedDatabase.ToolVersion
        );

        await scriptOwnerApplier.ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection));
        await SeedVenuesAsSuperuserAsync(scriptOwner);

        var (scriptMigratorRole, scriptMigratorDs) = await CreateBypassRlsMigratorAsync(
            scriptOwner
        );

        await using (scriptMigratorDs)
        {
            var script = MigrationScript
                .Write(
                    LanguageMigrations.Directory(ForcedWithCollection, change).Sequence,
                    AppliedDatabase.ToolVersion,
                    from: 2
                )
                .Script!;

            var errors = await scriptOwner.Superuser.RunWithPsqlAsync(
                script,
                role: scriptMigratorRole,
                stopsAtAnError: true
            );

            await Assert.That(errors).IsEqualTo(string.Empty);
            await Assert.That(await scriptOwner.IsForcedAsync("app", "venue")).IsTrue();

            var rows = await scriptOwner.Superuser.RowsAsync(
                "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
            );

            await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
        }

        // 3. Apply as a BYPASSRLS non-owner role when FORCE is off in the database: succeeds and keeps FORCE off.
        await using var unforcedOwner = await CreateOwnerAsync();

        var unforcedOwnerApplier = new MigrationApplier(
            unforcedOwner.DataSource,
            AppliedDatabase.ToolVersion
        );

        await unforcedOwnerApplier.ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection));
        await SeedVenuesAsSuperuserAsync(unforcedOwner);

        await unforcedOwner.ExecuteAsOwnerAsync(
            "ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;"
        );

        var (_, unforcedMigratorDs) = await CreateBypassRlsMigratorAsync(unforcedOwner);

        await using (unforcedMigratorDs)
        {
            var migratorApplier = new MigrationApplier(
                unforcedMigratorDs,
                AppliedDatabase.ToolVersion
            );

            var applied = await migratorApplier.ApplyAsync(
                LanguageMigrations.Directory(ForcedWithCollection, change)
            );

            await Assert.That(applied.Refusal).IsNull();
            await Assert.That(await unforcedOwner.IsForcedAsync("app", "venue")).IsFalse();
        }
    }

    [Test]
    public async Task Sqlite_applies_forced_policy_migrations_without_error()
    {
        await using var sqlite = SqliteAppliedDatabase.Create();

        await sqlite.AppliesAsync(
            UnforcedWithCollection,
            """
            module app;
            alter entity Venue {
              remove @postgres::policy(tenant_id == session::tenant_id);
              add @postgres::policy(tenant_id == session::tenant_id, force: true);
            }
            """
        );

        await Assert.That(await sqlite.TableSqlAsync("app.venue")).Contains("app.venue");
    }

    [Test]
    public async Task Sqlite_still_rejects_foreign_key_orphans_after_a_sql_block_on_a_forced_schema()
    {
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await sqlite.ApplyAsync(
            ForcedWithCollection,
            """
            module app;
            sqlite::sql { INSERT INTO "app.venue_tags" ("venue_id", "value") VALUES (999, 'orphan'); }
            """
        );

        await Assert.That(report.Refusal).IsNotNull();
    }

    private static async Task<NonSuperuserOwner> CreateOwnerAsync()
    {
        var superuser = await AppliedDatabase.CreateAsync();
        var role = $"migown_{Guid.NewGuid():N}";
        var dbName = new NpgsqlConnectionStringBuilder(superuser.ConnectionString).Database!;

        await superuser.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'migrator' NOSUPERUSER NOBYPASSRLS;
            GRANT CREATE ON DATABASE "{dbName}" TO {role};
            GRANT ALL ON SCHEMA public TO {role};
            """
        );

        var ownerConnection = new NpgsqlConnectionStringBuilder(superuser.ConnectionString)
        {
            Username = role,
            Password = "migrator",
            Timeout = 10,
        }.ConnectionString;

        var dataSource = GoodbPostgres.CreateDataSource(ownerConnection);

        return new NonSuperuserOwner(superuser, role, ownerConnection, dataSource);
    }

    private static async Task<(string Role, IDataSource DataSource)> CreateBypassRlsMigratorAsync(
        NonSuperuserOwner owner
    )
    {
        var role = $"migbyp_{Guid.NewGuid():N}";

        await owner.Superuser.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'migrator' NOSUPERUSER BYPASSRLS;
            GRANT USAGE, CREATE ON SCHEMA app TO {role};
            GRANT USAGE, CREATE ON SCHEMA goodb TO {role};
            GRANT ALL ON ALL TABLES IN SCHEMA goodb TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON app.venue TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.Superuser.ConnectionString)
        {
            Username = role,
            Password = "migrator",
            Timeout = 10,
        }.ConnectionString;

        return (role, GoodbPostgres.CreateDataSource(connection));
    }

    private static async Task SeedVenuesAsSuperuserAsync(NonSuperuserOwner owner) =>
        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            INSERT INTO app.venue_tags (venue_id, value) VALUES
              (1, 'north-tag'),
              (2, 'south-tag');
            """
        );

    private sealed class NonSuperuserOwner(
        AppliedDatabase superuser,
        string role,
        string ownerConnection,
        IDataSource dataSource
    ) : IAsyncDisposable
    {
        public AppliedDatabase Superuser => superuser;

        public string Role => role;

        public IDataSource DataSource => dataSource;

        public async Task<bool> IsForcedAsync(string schema, string table)
        {
            var rows = await superuser.RowsAsync(
                $"SELECT c.relforcerowsecurity::text FROM pg_class c "
                    + $"JOIN pg_namespace n ON n.oid = c.relnamespace "
                    + $"WHERE n.nspname = '{schema}' AND c.relname = '{table}'"
            );

            return rows.Single() == "true";
        }

        public async Task<string> PolicyOidAsync(string schema, string table, string policy)
        {
            var rows = await superuser.RowsAsync(
                $"SELECT p.oid::text FROM pg_policy p "
                    + $"JOIN pg_class c ON c.oid = p.polrelid "
                    + $"JOIN pg_namespace n ON n.oid = c.relnamespace "
                    + $"WHERE n.nspname = '{schema}' AND c.relname = '{table}' AND p.polname = '{policy}'"
            );

            return rows.Single();
        }

        public async Task ExecuteAsOwnerAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async Task ExecuteAsOwnerWithTenantAsync(string tenant, string sql)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            await using var setting = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', $1, true)",
                connection,
                transaction
            );

            setting.Parameters.Add(new NpgsqlParameter { Value = tenant });
            await setting.ExecuteNonQueryAsync();

            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }

        public async Task<List<string>> OwnerQueryAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();

            while (await reader.ReadAsync())
            {
                rows.Add(reader.GetString(0));
            }

            return rows;
        }

        public async Task<string> SeenByOwnerAsync(string table, string tenant)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            await using var setting = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', $1, true)",
                connection,
                transaction
            );

            setting.Parameters.Add(new NpgsqlParameter { Value = tenant });
            await setting.ExecuteNonQueryAsync();

            await using var command = new NpgsqlCommand(
                $"SELECT id::text FROM {table} ORDER BY id",
                connection,
                transaction
            );

            var ids = new List<string>();

            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    ids.Add(reader.GetString(0));
                }
            }

            await transaction.CommitAsync();

            return string.Join(',', ids);
        }

        public async ValueTask DisposeAsync()
        {
            await dataSource.DisposeAsync();
            await superuser.DisposeAsync();
        }
    }
}
