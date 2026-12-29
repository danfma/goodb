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
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          label: String?;
          note: String?;
          tags: Set<String>(table: "venue_tags");

          rules {
            postgres::policy(tenant_id == session::tenant_id, force: true);
          }
        }
        """;

    private const string UnforcedWithCollection = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          tags: Set<String>(table: "venue_tags");

          rules {
            postgres::policy(tenant_id == session::tenant_id);
          }
        }
        """;

    private const string TwoForcedWithRegion = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Region {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          code: String;

          rules {
            postgres::policy(tenant_id == session::tenant_id, force: true);
          }
        }
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          region: Region;
          score: Int;
          note: String?;

          rules {
            postgres::policy(tenant_id == session::tenant_id, force: true);
          }
        }
        """;

    private const string TwoForcedChange = """
        module app;
        create
        entity Audit {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          venue: Venue;
          region: Region;

          rules {
            postgres::policy(tenant_id == session::tenant_id, force: true);
          }
        }
        alter entity Venue { alter note: String? = "filled"; }
        update Venue v where v.score == 0 && v.region.code != "" set { v.score = 10 }
        """;

    private const string BypassRlsChange = """
        module app;
        create entity Audit {
          id: Int @primary;
          venue: Venue;
        }
        alter entity Venue { alter note: String? = "filled"; }
        update Venue v where v.score == 0 set { v.score = 10 }
        """;

    private const string UnforcedWithNote = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Venue {
          id: Int @primary;
          tenant_id: Uuid @default(session::tenant_id);
          score: Int;
          label: String?;
          note: String?;

          rules {
            postgres::policy(tenant_id == session::tenant_id);
          }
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
    public async Task Sql_block_turning_row_security_on_keeps_it_until_end_of_block_in_apply_and_script()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var schema = $$"""
            create module app;
            create session tenant_id: Uuid;
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              label: String?;
              note: String?;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
                postgres::policy(true, to: "{{owner.Role}}", name: "owner_all");
              }
            }
            """;

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(schema));

        await Assert.That(init.Refusal).IsNull();
        await SeedSimpleVenuesAsync(owner);

        // A multi-statement block that never touches row_security still fails loudly on a forced table.
        var untouchedBlock = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; postgres::sql { SELECT 1; UPDATE app.venue SET score = 99; }"
            )
        );

        await Assert.That(untouchedBlock.Refusal).IsNotNull();
        await Assert.That(untouchedBlock.Refusal!.Message).Contains("row-level security policy");

        // Turning row_security on inside a block lasts until the end of that block, then off is restored before the
        // next change.
        const string txBlockFollowedByGuard = """
            module app;
            postgres::sql {
              SET LOCAL row_security = on;
              UPDATE app.venue SET score = 77;
            }
            postgres::sql {
              UPDATE app.venue SET score = 88;
            }
            """;

        var txGuarded = await applier.ApplyAsync(
            LanguageMigrations.Directory(schema, txBlockFollowedByGuard)
        );

        await Assert.That(txGuarded.Refusal).IsNotNull();
        await Assert.That(txGuarded.Refusal!.Message).Contains("row-level security policy");

        await Assert
            .That(txGuarded.Refusal.Statement?.Sql)
            .IsEqualTo("UPDATE app.venue SET score = 88");

        const string txBlock = """
            module app;
            postgres::sql {
              SET LOCAL row_security = on;
              UPDATE app.venue SET score = 77;
            }
            """;

        var txApplied = await applier.ApplyAsync(LanguageMigrations.Directory(schema, txBlock));

        await Assert.That(txApplied.Refusal).IsNull();

        var afterTx = await owner.Superuser.RowsAsync(
            "SELECT score::text FROM app.venue ORDER BY id"
        );

        await Assert.That(afterTx).IsEquivalentTo(["77", "77"]);

        // Same behaviour without a transaction (where each sql block holds one statement): a DO block that turns
        // row_security on succeeds for its own work, and off is restored at the end of the block before the next one.
        const string noTxBlock = """
            without transaction;
            postgres::sql {
              DO $$
              BEGIN
                PERFORM set_config('row_security', 'on', false);
                UPDATE app.venue SET score = 55;
              END
              $$;
            }
            """;

        var noTxApplied = await applier.ApplyAsync(
            LanguageMigrations.Directory(schema, txBlock, noTxBlock)
        );

        await Assert.That(noTxApplied.Refusal).IsNull();

        var afterNoTx = await owner.Superuser.RowsAsync(
            "SELECT score::text FROM app.venue ORDER BY id"
        );

        await Assert.That(afterNoTx).IsEquivalentTo(["55", "55"]);

        const string noTxBlockFollowedByGuard = """
            without transaction;
            postgres::sql {
              DO $$
              BEGIN
                PERFORM set_config('row_security', 'on', false);
                UPDATE app.venue SET score = 66;
              END
              $$;
            }
            postgres::sql {
              UPDATE app.venue SET score = 99;
            }
            """;

        var noTxGuarded = await applier.ApplyAsync(
            LanguageMigrations.Directory(schema, txBlock, noTxBlock, noTxBlockFollowedByGuard)
        );

        await Assert.That(noTxGuarded.Refusal).IsNotNull();
        await Assert.That(noTxGuarded.Refusal!.Message).Contains("row-level security policy");

        await Assert
            .That(noTxGuarded.Refusal.Statement?.Sql)
            .IsEqualTo("UPDATE app.venue SET score = 99");

        // First block ran with on and stayed (without a transaction); second block failed with off again.
        var afterNoTxGuard = await owner.Superuser.RowsAsync(
            "SELECT score::text FROM app.venue ORDER BY id"
        );

        await Assert.That(afterNoTxGuard).IsEquivalentTo(["66", "66"]);

        // Script path: both transactional and without-transaction blocks behave identically under psql.
        await using var scripted = await CreateOwnerAsync();

        var scriptedSchema = $$"""
            create module app;
            create session tenant_id: Uuid;
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              label: String?;
              note: String?;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
                postgres::policy(true, to: "{{scripted.Role}}", name: "owner_all");
              }
            }
            """;

        await new MigrationApplier(scripted.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(scriptedSchema)
        );

        await SeedSimpleVenuesAsync(scripted);

        var txScriptErrors = await scripted.Superuser.RunWithPsqlAsync(
            ScriptFromSecond(scriptedSchema, txBlock, noTxBlock),
            role: scripted.Role,
            stopsAtAnError: true
        );

        await Assert.That(txScriptErrors).IsEqualTo(string.Empty);

        var scriptedScores = await scripted.Superuser.RowsAsync(
            "SELECT score::text FROM app.venue ORDER BY id"
        );

        await Assert.That(scriptedScores).IsEquivalentTo(["55", "55"]);

        var guardedScriptErrors = await scripted.Superuser.RunWithPsqlAsync(
            MigrationScript
                .Write(
                    LanguageMigrations
                        .Directory(scriptedSchema, txBlock, noTxBlock, noTxBlockFollowedByGuard)
                        .Sequence,
                    AppliedDatabase.ToolVersion,
                    from: 4
                )
                .Script!,
            role: scripted.Role,
            stopsAtAnError: true
        );

        await Assert.That(guardedScriptErrors).Contains("row-level security policy");

        var scriptedAfterGuard = await scripted.Superuser.RowsAsync(
            "SELECT score::text FROM app.venue ORDER BY id"
        );

        await Assert.That(scriptedAfterGuard).IsEquivalentTo(["66", "66"]);
    }

    [Test]
    public async Task Row_security_refusal_adds_way_out_note_and_missing_grant_does_not()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        const string schema = """
            create module app;
            create session tenant_id: Uuid;
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              note: String?;

              rules {
                postgres::policy(tenant_id == session::tenant_id);
              }
            }
            create entity Plain {
              id: Int @primary;
              title: String;
            }
            """;

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(schema));

        await Assert.That(init.Refusal).IsNull();

        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, note) VALUES (1, '{North}', 0, NULL);
            INSERT INTO app.plain (id, title) VALUES (1, 'old');
            """
        );

        // Manually force app.venue outside the schema so both data statement / fill and sql block hit 42501 from
        // row_security = off.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var dataReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; update Venue v where v.score == 0 set { v.score = 10 }"
            )
        );

        await Assert.That(dataReport.Refusal).IsNotNull();

        await Assert
            .That(dataReport.Refusal!.Message)
            .Contains("force: true")
            .And.Contains("BYPASSRLS")
            .And.DoesNotContain("lift and restore");

        var fillReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; alter entity Venue { alter note: String? = \"filled\"; }"
            )
        );

        await Assert.That(fillReport.Refusal).IsNotNull();

        await Assert
            .That(fillReport.Refusal!.Message)
            .Contains("force: true")
            .And.Contains("BYPASSRLS")
            .And.DoesNotContain("lift and restore");

        var sqlReport = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; postgres::sql { UPDATE app.venue SET score = 99; }"
            )
        );

        await Assert.That(sqlReport.Refusal).IsNotNull();

        await Assert
            .That(sqlReport.Refusal!.Message)
            .Contains("FORCE ROW LEVEL SECURITY")
            .And.Contains("row_security = on");

        // A role without GRANT on an unpoliced table fails with the same SQLSTATE (42501), and must NOT get the
        // row-security note.
        var limitedRole = $"miglim_{Guid.NewGuid():N}";

        await owner.Superuser.ExecuteAsync(
            $"""
            CREATE ROLE {limitedRole} LOGIN PASSWORD 'migrator' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA app TO {limitedRole};
            GRANT USAGE, CREATE ON SCHEMA goodb TO {limitedRole};
            GRANT ALL ON ALL TABLES IN SCHEMA goodb TO {limitedRole};
            """
        );

        var limitedConnection = new NpgsqlConnectionStringBuilder(owner.Superuser.ConnectionString)
        {
            Username = limitedRole,
            Password = "migrator",
            Timeout = 10,
        }.ConnectionString;

        await using var limitedDataSource = GoodbPostgres.CreateDataSource(limitedConnection);
        var limitedApplier = new MigrationApplier(limitedDataSource, AppliedDatabase.ToolVersion);

        var missingGrantSql = await limitedApplier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; postgres::sql { UPDATE app.plain SET title = 'new'; }"
            )
        );

        await Assert.That(missingGrantSql.Refusal).IsNotNull();
        await Assert.That(missingGrantSql.Refusal!.Message).Contains("42501");

        await Assert
            .That(missingGrantSql.Refusal.Message)
            .DoesNotContain("row_security = off")
            .And.DoesNotContain("FORCE ROW LEVEL SECURITY")
            .And.DoesNotContain("BYPASSRLS");

        var missingGrantData = await limitedApplier.ApplyAsync(
            LanguageMigrations.Directory(
                schema,
                "module app; update Plain p where p.id == 1 set { p.title = \"new\" }"
            )
        );

        await Assert.That(missingGrantData.Refusal).IsNotNull();
        await Assert.That(missingGrantData.Refusal!.Message).Contains("42501");

        await Assert
            .That(missingGrantData.Refusal.Message)
            .DoesNotContain("row_security = off")
            .And.DoesNotContain("FORCE ROW LEVEL SECURITY")
            .And.DoesNotContain("BYPASSRLS");

        // Also verify PostgresException.Data carries File/Routine on real PostgreSQL for both 42501 sources.
        await using var conn = new NpgsqlConnection(limitedConnection);
        await conn.OpenAsync();
        await using var grantCmd = new NpgsqlCommand("UPDATE app.plain SET title = 'x'", conn);

        var grantEx = await Assert
            .That(async () => await grantCmd.ExecuteNonQueryAsync())
            .Throws<PostgresException>();

        await Assert.That(grantEx!.SqlState).IsEqualTo("42501");
        await Assert.That(grantEx.Data["File"] as string).IsNotEqualTo("rls.c");

        await using var ownerConn = new NpgsqlConnection(owner.ConnectionString);
        await ownerConn.OpenAsync();

        await using var rlsCmd = new NpgsqlCommand(
            "BEGIN; SET LOCAL row_security = off; UPDATE app.venue SET score = 1; COMMIT;",
            ownerConn
        );

        var rlsEx = await Assert
            .That(async () => await rlsCmd.ExecuteNonQueryAsync())
            .Throws<PostgresException>();

        await Assert.That(rlsEx!.SqlState).IsEqualTo("42501");
        await Assert.That(rlsEx.Data["File"] as string).IsEqualTo("rls.c");
        await Assert.That(rlsEx.Data["Routine"] as string).IsEqualTo("check_enable_rls");
    }

    [Test]
    public async Task Call_default_and_sql_check_calling_function_over_forced_table_fail_loudly_and_pure_ones_succeed()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        const string initial = """
            create module app;
            create session tenant_id: Uuid;
            create function count_venues(): Int = postgres::"app.count_venues";
            create function fixed_number(): Int = postgres::"app.fixed_number";
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              label: String?;
              note: String?;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
            }
            create entity Report {
              id: Int @primary;
              code: Int;
            }
            """;

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(initial));

        await Assert.That(init.Refusal).IsNull();

        await owner.ExecuteAsOwnerAsync(
            """
            CREATE FUNCTION app.count_venues() RETURNS integer LANGUAGE sql AS 'SELECT count(*)::integer FROM app.venue';
            CREATE FUNCTION app.has_venues(v integer) RETURNS boolean LANGUAGE sql AS 'SELECT EXISTS (SELECT 1 FROM app.venue) OR v >= 0';
            CREATE FUNCTION app.fixed_number() RETURNS integer LANGUAGE sql AS 'SELECT 42';
            """
        );

        await SeedSimpleVenuesAsync(owner);
        await owner.Superuser.ExecuteAsync("INSERT INTO app.report (id, code) VALUES (1, 7);");

        // Adding a column with @default(f()) where f reads a forced table must fail loudly (42501), not silently fill 0.
        var addCallDefault = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                initial,
                "module app; alter entity Report { add seen: Int @default(count_venues()); }"
            )
        );

        await Assert.That(addCallDefault.Refusal).IsNotNull();

        await Assert.That(addCallDefault.Refusal!.Message).Contains("row-level security policy");

        // Adding a SQL check calling a function that reads a forced table must fail loudly (42501), not silently pass.
        var addSqlCheck = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                initial,
                """
                module app;
                alter entity Report {
                  add postgres::check("app.has_venues(code)", language: "sql", name: "report_has_venues");
                }
                """
            )
        );

        await Assert.That(addSqlCheck.Refusal).IsNotNull();

        await Assert.That(addSqlCheck.Refusal!.Message).Contains("row-level security policy");

        // A call default and a SQL check that do not read a policed table still succeed on the forced table itself.
        var pureChanges = await applier.ApplyAsync(
            LanguageMigrations.Directory(
                initial,
                """
                module app;
                alter entity Venue {
                  add magic: Int @default(fixed_number());
                  add postgres::check("score >= 0", language: "sql", name: "venue_score_non_negative");
                }
                """
            )
        );

        await Assert.That(pureChanges.Refusal).IsNull();

        var magics = await owner.Superuser.RowsAsync(
            "SELECT magic::text FROM app.venue ORDER BY id"
        );

        await Assert.That(magics).IsEquivalentTo(["42", "42"]);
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
              remove postgres::policy(tenant_id == session::tenant_id);
              add postgres::policy(tenant_id == session::tenant_id, force: true);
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
              remove postgres::policy(tenant_id == session::tenant_id, force: true);
              add postgres::policy(tenant_id == session::tenant_id);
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
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              tags: Set<String>(table: "venue_tags");
              notes: List<String>(table: "venue_notes");

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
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
            create
            entity Parent {
              id: Int @primary;
              tenant_id: Uuid;
              code: String @unique;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
            }
            create
            entity Child {
              id: Int @primary;
              tenant_id: Uuid;
              parent: Parent;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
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
    public async Task Undeclared_FORCE_in_database_fails_loudly_on_data_statement_fill_and_sql_block_in_apply()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        var init = await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));

        await Assert.That(init.Refusal).IsNull();
        await SeedSimpleVenuesAsync(owner);

        // Manually enable FORCE on a table whose schema declares no force: true anywhere in the project.
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var statements = new[]
        {
            "module app; update Venue v where v.score == 0 set { v.score = 10 }",
            "module app; delete Venue v where v.id == 1;",
            "module app; alter entity Venue { alter note: String? = \"filled\"; }",
            "module app; postgres::sql { UPDATE app.venue SET score = 99; }",
        };

        foreach (var statement in statements)
        {
            var report = await applier.ApplyAsync(
                LanguageMigrations.Directory(UnforcedWithNote, statement)
            );

            await Assert.That(report.Refusal).IsNotNull();
            await Assert.That(report.Refusal!.Message).Contains("row-level security policy");
        }
    }

    [Test]
    public async Task Undeclared_FORCE_in_database_fails_loudly_on_data_statement_fill_and_sql_block_in_script()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        await applier.ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));
        await SeedSimpleVenuesAsync(owner);
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue FORCE ROW LEVEL SECURITY;");

        var statements = new[]
        {
            "module app; update Venue v where v.score == 0 set { v.score = 10 }",
            "module app; alter entity Venue { alter note: String? = \"filled\"; }",
            "module app; postgres::sql { UPDATE app.venue SET score = 99; }",
        };

        foreach (var statement in statements)
        {
            var script = ScriptFromSecond(UnforcedWithNote, statement);

            var errors = await owner.Superuser.RunWithPsqlAsync(
                script,
                role: owner.Role,
                stopsAtAnError: true
            );

            await Assert.That(errors).Contains("row-level security policy");
        }
    }

    [Test]
    public async Task Table_that_became_external_while_still_forced_fails_loudly_on_data_statement_and_sql_block()
    {
        const string initial = """
            create module app;
            create session tenant_id: Uuid;
            create
            entity Venue {
              id: Int @primary;
              tenant_id: Uuid @default(session::tenant_id);
              score: Int;
              label: String?;
              note: String?;

              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true);
              }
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

        await SeedSimpleVenuesAsync(owner);

        await owner.Superuser.ExecuteAsync(
            "INSERT INTO app.audit (id, venue_id, synced) VALUES (1, 1, false), (2, 2, false);"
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
        await SeedSimpleVenuesAsync(appliedOwner);

        var applied = await applier.ApplyAsync(
            LanguageMigrations.Directory(UnforcedWithNote, work)
        );

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2, 1]);

        var appliedRows = await appliedOwner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || label || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(appliedRows).IsEquivalentTo(["1:15:backfilled:filled"]);

        await using var scriptedOwner = await CreateOwnerAsync();

        await new MigrationApplier(
            scriptedOwner.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(UnforcedWithNote));

        await SeedSimpleVenuesAsync(scriptedOwner);

        var errors = await scriptedOwner.Superuser.RunWithPsqlAsync(
            ScriptFromSecond(UnforcedWithNote, work),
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
    public async Task Fill_data_statement_and_foreign_key_preserve_mixed_FORCE_states_in_apply()
    {
        await using var owner = await CreateOwnerAsync();
        var applier = new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion);

        await applier.ApplyAsync(LanguageMigrations.Directory(TwoForcedWithRegion));
        await SeedRegionAndVenuesAsync(owner);
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;");

        var applied = await applier.ApplyAsync(
            LanguageMigrations.Directory(TwoForcedWithRegion, TwoForcedChange)
        );

        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2]);
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await owner.IsForcedAsync("app", "region")).IsTrue();
        await Assert.That(await owner.IsForcedAsync("app", "audit")).IsTrue();

        var rows = await owner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
    }

    [Test]
    public async Task Fill_data_statement_and_foreign_key_preserve_mixed_FORCE_states_in_script()
    {
        await using var owner = await CreateOwnerAsync();

        await new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(TwoForcedWithRegion)
        );

        await SeedRegionAndVenuesAsync(owner);
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;");

        var errors = await owner.Superuser.RunWithPsqlAsync(
            ScriptFromSecond(TwoForcedWithRegion, TwoForcedChange),
            role: owner.Role,
            stopsAtAnError: true
        );

        await Assert.That(errors).IsEqualTo(string.Empty);
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await owner.IsForcedAsync("app", "region")).IsTrue();
        await Assert.That(await owner.IsForcedAsync("app", "audit")).IsTrue();

        var rows = await owner.Superuser.RowsAsync(
            "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
    }

    [Test]
    public async Task Baseline_without_FORCE_reports_ORM554_and_keeps_FORCE_off_through_fill_and_fk()
    {
        await using var owner = await CreateOwnerAsync();

        await owner.ExecuteAsOwnerAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.region (id integer PRIMARY KEY, tenant_id uuid NOT NULL, code text NOT NULL);
            CREATE TABLE app.venue (id integer PRIMARY KEY, tenant_id uuid NOT NULL, region_id integer NOT NULL REFERENCES app.region(id), score integer NOT NULL, note text);
            ALTER TABLE app.region ENABLE ROW LEVEL SECURITY;
            ALTER TABLE app.venue ENABLE ROW LEVEL SECURITY;
            """
        );

        await SeedRegionAndVenuesAsync(owner);

        var baselineDir = LanguageMigrations.Directory(TwoForcedWithRegion);

        var recorder = new MigrationRecorder(
            baselineDir,
            owner.DataSource,
            AppliedDatabase.ToolVersion
        );

        var baselined = await recorder.BaselineAsync();

        await Assert.That(baselined.Refusal).IsNull();

        var status = await new MigrationStatusReader(
            baselineDir.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(owner.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).Contains("ORM554");

        var afterBaseline = await new MigrationApplier(
            owner.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(TwoForcedWithRegion, TwoForcedChange));

        await Assert.That(afterBaseline.Refusal).IsNull();
        await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
        await Assert.That(await owner.IsForcedAsync("app", "region")).IsFalse();
    }

    [Test]
    public async Task Role_with_BYPASSRLS_and_grants_without_ownership_runs_fill_data_and_fk_in_apply()
    {
        await using var owner = await CreateOwnerAsync();

        await new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(ForcedWithCollection)
        );

        await SeedVenuesAsSuperuserAsync(owner);

        var (_, migratorDataSource) = await CreateBypassRlsMigratorAsync(owner);

        await using (migratorDataSource)
        {
            var applied = await new MigrationApplier(
                migratorDataSource,
                AppliedDatabase.ToolVersion
            ).ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection, BypassRlsChange));

            await Assert.That(applied.Refusal).IsNull();
            await Assert.That(applied.Rows.Select(x => x.Count)).IsEquivalentTo([2]);
            await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

            var rows = await owner.Superuser.RowsAsync(
                "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
            );

            await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
        }
    }

    [Test]
    public async Task Role_with_BYPASSRLS_and_grants_without_ownership_runs_fill_data_and_fk_in_script()
    {
        await using var owner = await CreateOwnerAsync();

        await new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(ForcedWithCollection)
        );

        await SeedVenuesAsSuperuserAsync(owner);

        var (migratorRole, migratorDataSource) = await CreateBypassRlsMigratorAsync(owner);

        await using (migratorDataSource)
        {
            var errors = await owner.Superuser.RunWithPsqlAsync(
                ScriptFromSecond(ForcedWithCollection, BypassRlsChange),
                role: migratorRole,
                stopsAtAnError: true
            );

            await Assert.That(errors).IsEqualTo(string.Empty);
            await Assert.That(await owner.IsForcedAsync("app", "venue")).IsTrue();

            var rows = await owner.Superuser.RowsAsync(
                "SELECT id || ':' || score || ':' || note FROM app.venue ORDER BY id"
            );

            await Assert.That(rows).IsEquivalentTo(["1:10:filled", "2:10:filled"]);
        }
    }

    [Test]
    public async Task Role_with_BYPASSRLS_and_grants_keeps_FORCE_off_when_table_is_unforced()
    {
        await using var owner = await CreateOwnerAsync();

        await new MigrationApplier(owner.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            LanguageMigrations.Directory(ForcedWithCollection)
        );

        await SeedVenuesAsSuperuserAsync(owner);
        await owner.ExecuteAsOwnerAsync("ALTER TABLE app.venue NO FORCE ROW LEVEL SECURITY;");

        var (_, migratorDataSource) = await CreateBypassRlsMigratorAsync(owner);

        await using (migratorDataSource)
        {
            var applied = await new MigrationApplier(
                migratorDataSource,
                AppliedDatabase.ToolVersion
            ).ApplyAsync(LanguageMigrations.Directory(ForcedWithCollection, BypassRlsChange));

            await Assert.That(applied.Refusal).IsNull();
            await Assert.That(await owner.IsForcedAsync("app", "venue")).IsFalse();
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
              remove postgres::policy(tenant_id == session::tenant_id);
              add postgres::policy(tenant_id == session::tenant_id, force: true);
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

    private static string ScriptFromSecond(params string[] migrations) =>
        MigrationScript
            .Write(
                LanguageMigrations.Directory(migrations).Sequence,
                AppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

    private static async Task SeedSimpleVenuesAsync(NonSuperuserOwner owner) =>
        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.venue (id, tenant_id, score, label, note) VALUES
              (1, '{North}', 0, NULL, NULL),
              (2, '{South}', 0, NULL, NULL);
            """
        );

    private static async Task SeedRegionAndVenuesAsync(NonSuperuserOwner owner) =>
        await owner.Superuser.ExecuteAsync(
            $"""
            INSERT INTO app.region (id, tenant_id, code) VALUES
              (1, '{North}', 'N'),
              (2, '{South}', 'S');
            INSERT INTO app.venue (id, tenant_id, region_id, score, note) VALUES
              (1, '{North}', 1, 0, NULL),
              (2, '{South}', 2, 0, NULL);
            """
        );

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

        public string ConnectionString => ownerConnection;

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
