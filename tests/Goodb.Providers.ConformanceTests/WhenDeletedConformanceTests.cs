using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Providers.ConformanceTests.Schema.WhenDeleted;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 084: runtime proofs of <c>@when_deleted(delete | null)</c> on PostgreSQL and SQLite — both rules, 3-table
/// chain, self-referencing tree, composite key, shared parts (both <c>delete</c> and PostgreSQL 15+ <c>SET NULL (col)</c>),
/// unique key, inheritance, RLS bypass, <c>@concurrency</c>, row counts, triggers, index plans, and PostgreSQL lock modes.
/// </summary>
public sealed class WhenDeletedConformanceTests
{
    [Test]
    public async Task Both_rules_three_table_chain_row_count_and_concurrency_hold_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddAccount(1, "Acme");
            await session.AddAccount(2, "Beta");
            await session.AddLead(10, "Alice");
            await session.AddLead(20, "Bob");

            await session.AddContract(100, 1, 10);
            await session.AddContract(101, 1, 20);
            await session.AddContract(102, 2, 10);

            await session.AddInvoice(1000, 100, 50);
            await session.AddInvoice(1001, 101, 75);
            await session.AddInvoice(1002, 102, 90);

            await session.AddNote(2000, 100, "first");
            await session.AddNote(2001, 102, "second");

            // Deleting Lead 10 nulls Contract 100 and 102 without incrementing @concurrency, and returns count 1.
            var deletedLeads = await session.RemoveLead(10);

            var contractsAfterLead = await session.AllContracts().ToListAsync();

            var contractSummaryAfterLead = string.Join(
                ",",
                contractsAfterLead.Select(x =>
                    $"{x.Id}:{x.Account.Id}:{Shown(x.Lead?.Id)}:v{x.Version}"
                )
            );

            // Deleting Account 1 cascades Contract 100 & 101 -> cascades Invoice 1000 & 1001 -> nulls Note 2000.
            // Row count is 1 (only Account), not 1 + cascaded children.
            var deletedAccounts = await session.RemoveAccount(1);

            var contractsAfterAccount = await session.AllContracts().ToListAsync();
            var invoicesAfterAccount = await session.AllInvoices().ToListAsync();
            var notesAfterAccount = await session.AllNotes().ToListAsync();

            return
            [
                deletedLeads.ToString(CultureInfo.InvariantCulture),
                contractSummaryAfterLead,
                deletedAccounts.ToString(CultureInfo.InvariantCulture),
                string.Join(
                    ",",
                    contractsAfterAccount.Select(x =>
                        $"{x.Id}:{x.Account.Id}:{Shown(x.Lead?.Id)}:v{x.Version}"
                    )
                ),
                string.Join(",", invoicesAfterAccount.Select(x => $"{x.Id}:{x.Contract.Id}")),
                string.Join(",", notesAfterAccount.Select(x => $"{x.Id}:{Shown(x.Contract?.Id)}")),
            ];
        });

        string[] expected =
        [
            "1",
            "100:1:-:v0,101:1:20:v0,102:2:-:v0",
            "1",
            "102:2:-:v0",
            "1002:102",
            "2000:-,2001:102",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Self_referencing_tree_cascades_and_nulls_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddBranch(1, null);
            await session.AddBranch(2, 1);
            await session.AddBranch(3, 2);
            await session.AddBranch(4, null);

            await session.AddFolder(1, null);
            await session.AddFolder(2, 1);
            await session.AddFolder(3, 2);

            var removedBranch = await session.RemoveBranch(1);
            var removedFolder = await session.RemoveFolder(1);

            var branches = await session.AllBranches().ToListAsync();
            var folders = await session.AllFolders().ToListAsync();

            return
            [
                removedBranch.ToString(CultureInfo.InvariantCulture),
                string.Join(",", branches.Select(x => $"{x.Id}:{Shown(x.Parent?.Id)}")),
                removedFolder.ToString(CultureInfo.InvariantCulture),
                string.Join(",", folders.Select(x => $"{x.Id}:{Shown(x.Parent?.Id)}")),
            ];
        });

        string[] expected = ["1", "4:-", "1", "2:-,3:2"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Composite_key_shared_part_delete_unique_key_and_inheritance_work_on_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            // Composite PK target: both delete and null (with all-or-none check on optional composite backup).
            await session.AddSlot(1, 10);
            await session.AddSlot(1, 20);
            await session.AddSlot(2, 30);

            await session.AddBooking(1, new SlotKey(1, 10), new SlotKey(1, 20));
            await session.AddBooking(2, new SlotKey(2, 30), new SlotKey(1, 20));

            await session.RemoveSlot(1, 20);
            await session.RemoveSlot(1, 10);

            var bookings = await session.AllBookings().ToListAsync();

            // Shared part with delete (allowed on both databases).
            await session.AddTenantOwner(1, 7);
            await session.AddTenantOwner(2, 8);
            await session.AddTenantItem(10, 7, 1);
            await session.AddTenantItem(20, 8, 2);
            await session.RemoveTenantOwner(1);

            var tenantItems = await session.AllTenantItems().ToListAsync();

            // Reference in @unique(lead, tag): two leads with same tag both become NULL cleanly; account delete frees key.
            await session.AddAccount(1, "A");
            await session.AddAccount(2, "B");
            await session.AddLead(1, "L1");
            await session.AddLead(2, "L2");

            await session.AddTaggedDeal(1, 1, 1, "vip");
            await session.AddTaggedDeal(2, 2, 2, "vip");

            await session.RemoveLead(1);
            await session.RemoveLead(2);
            await session.RemoveAccount(1);

            var deals = await session.AllTaggedDeals().ToListAsync();

            // Inherited via abstract entity and trait.
            await session.AddAccount(3, "C");
            await session.AddAccount(4, "D");
            await session.AddLead(3, "L3");
            await session.AddLedgerEntry(1, 3, 3);
            await session.AddLedgerEntry(2, 4, 3);
            await session.RemoveLead(3);
            await session.RemoveAccount(3);

            var entries = await session.AllLedgerEntries().ToListAsync();

            return
            [
                string.Join(
                    ",",
                    bookings.Select(x =>
                        $"{x.Id}:{x.Slot.Zone}/{x.Slot.Code}:{Shown(x.Backup?.Zone)}/{Shown(x.Backup?.Code)}"
                    )
                ),
                string.Join(",", tenantItems.Select(x => $"{x.Id}:{x.TenantId}:{x.Owner.Id}")),
                string.Join(
                    ",",
                    deals.Select(x => $"{x.Id}:{x.Account.Id}:{Shown(x.Lead?.Id)}:{x.Tag}")
                ),
                string.Join(",", entries.Select(x => $"{x.Id}:{x.Account.Id}:{Shown(x.Lead?.Id)}")),
            ];
        });

        string[] expected = ["2:2/30:-/-", "20:8:2", "2:2:-:vip", "2:4:-"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Triggers_fire_on_cascade_delete_and_set_null_on_both_databases()
    {
        await using var pg = await ProviderHarness.CreateAsync("postgres");
        await using var sq = await ProviderHarness.CreateAsync("sqlite");

        // PostgreSQL triggers.
        await ExecutePostgresAsync(
            pg.ConnectionString,
            """
            CREATE TABLE when_deleted.audit (event text NOT NULL);

            CREATE FUNCTION when_deleted.log_delete() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                INSERT INTO when_deleted.audit VALUES ('del:' || OLD.id);
                RETURN OLD;
            END $$;

            CREATE FUNCTION when_deleted.log_update() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                INSERT INTO when_deleted.audit VALUES ('upd:' || NEW.id || ':' || coalesce(NEW.lead_id::text, 'null'));
                RETURN NEW;
            END $$;

            CREATE TRIGGER tr_contract_del AFTER DELETE ON when_deleted.contract
                FOR EACH ROW EXECUTE FUNCTION when_deleted.log_delete();

            CREATE TRIGGER tr_contract_upd AFTER UPDATE ON when_deleted.contract
                FOR EACH ROW EXECUTE FUNCTION when_deleted.log_update();
            """
        );

        await using (var session = await pg.Factory.OpenSessionAsync())
        {
            await session.AddAccount(1, "A");
            await session.AddLead(10, "L");
            await session.AddContract(100, 1, 10);
            await session.RemoveLead(10);
            await session.RemoveAccount(1);
        }

        var pgEvents = await QueryPostgresAsync(
            pg.ConnectionString,
            "SELECT event FROM when_deleted.audit ORDER BY ctid"
        );

        await Assert.That(pgEvents).IsEquivalentTo(["upd:100:null", "del:100"]);

        // SQLite triggers.
        await ExecuteSqliteAsync(
            sq.ConnectionString,
            """
            CREATE TABLE audit (event TEXT NOT NULL);

            CREATE TRIGGER tr_contract_del AFTER DELETE ON "when_deleted.contract"
            BEGIN
                INSERT INTO audit VALUES ('del:' || OLD.id);
            END;

            CREATE TRIGGER tr_contract_upd AFTER UPDATE ON "when_deleted.contract"
            BEGIN
                INSERT INTO audit VALUES ('upd:' || NEW.id || ':' || coalesce(CAST(NEW.lead_id AS TEXT), 'null'));
            END;
            """
        );

        await using (var session = await sq.Factory.OpenSessionAsync())
        {
            await session.AddAccount(1, "A");
            await session.AddLead(10, "L");
            await session.AddContract(100, 1, 10);
            await session.RemoveLead(10);
            await session.RemoveAccount(1);
        }

        var sqEvents = await QuerySqliteAsync(
            sq.ConnectionString,
            "SELECT event FROM audit ORDER BY rowid"
        );

        await Assert.That(sqEvents).IsEquivalentTo(["upd:100:null", "del:100"]);
    }

    [Test]
    public async Task Index_over_reference_is_used_instead_of_table_scan_on_both_databases()
    {
        await using var pg = await ProviderHarness.CreateAsync("postgres");
        await using var sq = await ProviderHarness.CreateAsync("sqlite");

        await using (var session = await pg.Factory.OpenSessionAsync())
        {
            for (var i = 1; i <= 50; i++)
            {
                await session.AddAccount(i, $"A{i}");

                for (var j = 0; j < 10; j++)
                {
                    var id = (i - 1) * 10 + j + 1;
                    await session.AddContract(id, i, null);
                    await session.AddIndexedContract(id, i);
                }
            }
        }

        await ExecutePostgresAsync(
            pg.ConnectionString,
            "ANALYZE when_deleted.contract; ANALYZE when_deleted.indexed_contract;"
        );

        var pgUnindexed = string.Join(
            "\n",
            await QueryPostgresAsync(
                pg.ConnectionString,
                "EXPLAIN (COSTS OFF) SELECT id FROM when_deleted.contract WHERE account_id = 1"
            )
        );

        var pgIndexed = string.Join(
            "\n",
            await QueryPostgresAsync(
                pg.ConnectionString,
                "EXPLAIN (COSTS OFF) SELECT id FROM when_deleted.indexed_contract WHERE account_id = 1"
            )
        );

        await Assert.That(pgUnindexed).Contains("Seq Scan");
        await Assert.That(pgIndexed).Contains("Index");

        var sqUnindexed = string.Join(
            "\n",
            await QuerySqliteAsync(
                sq.ConnectionString,
                "EXPLAIN QUERY PLAN SELECT id FROM \"when_deleted.contract\" WHERE account_id = 1"
            )
        );

        var sqIndexed = string.Join(
            "\n",
            await QuerySqliteAsync(
                sq.ConnectionString,
                "EXPLAIN QUERY PLAN SELECT id FROM \"when_deleted.indexed_contract\" WHERE account_id = 1"
            )
        );

        await Assert.That(sqUnindexed).Contains("SCAN");
        await Assert.That(sqIndexed).Contains("SEARCH");
        await Assert.That(sqIndexed).Contains("INDEX");
    }

    [Test]
    public async Task PostgreSql_shared_part_null_only_nulls_own_columns_and_preserves_shared_key()
    {
        const string migration = """
            create module shared_null

            create entity Lead {
                id: Int @primary
                tenant_id: Int

                rules {
                  unique(tenant_id, id)
                }
            }

            create entity Contract {
                id: Int
                tenant_id: Int
                lead: Lead? by (tenant_id shared, id) @when_deleted(null)

                rules {
                  primary(tenant_id, id)
                }
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        var reading = ReadableDirectory.From(
            LanguageMigrations.Files([migration]),
            target: TargetDatabase.PostgreSql
        );

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();

        var prepared = PreparedDirectory.Of(
            reading.Directory!,
            PostgreSqlMigrationDatabase.Instance
        );

        var applied = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(prepared);

        await Assert.That(applied.Refusal).IsNull();

        await database.ExecuteAsync(
            """
            INSERT INTO shared_null.lead (id, tenant_id) VALUES (10, 7), (20, 8);
            INSERT INTO shared_null.contract (id, tenant_id, lead_id) VALUES (1, 7, 10), (2, 8, 20);
            DELETE FROM shared_null.lead WHERE id = 10;
            """
        );

        var rows = await database.RowsAsync(
            "SELECT id || ':' || tenant_id || ':' || coalesce(lead_id::text, '-') FROM shared_null.contract ORDER BY id"
        );

        await Assert.That(rows).IsEquivalentTo(["1:7:-", "2:8:20"]);
    }

    [Test]
    public async Task PostgreSql_RLS_policies_including_FORCE_do_not_hold_cascade_or_set_null()
    {
        await using var superuser = await AppliedDatabase.CreateAsync();

        var directory = LanguageMigrations.Directory(
            """
            create module sec
            create session secret: String

            create entity Account { id: Int @primary }
            create entity Lead { id: Int @primary }

            create
            entity Contract {
                id: Int @primary
                secret: String
                account: Account @when_deleted(delete)
                lead: Lead? @when_deleted(null)

                rules {
                  postgres::policy(secret == session::secret, force: true)
                }
            }
            """
        );

        var applier = new MigrationApplier(superuser.DataSource, AppliedDatabase.ToolVersion);
        var applied = await applier.ApplyAsync(directory);

        await Assert.That(applied.Refusal).IsNull();

        await superuser.ExecuteAsync(
            """
            CREATE ROLE app_user LOGIN PASSWORD 'pw' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA sec TO app_user;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA sec TO app_user;
            INSERT INTO sec.account VALUES (1), (2);
            INSERT INTO sec.lead VALUES (10);
            INSERT INTO sec.contract (id, secret, account_id, lead_id) VALUES
                (100, 'hidden', 1, 10),
                (101, 'hidden', 2, 10);
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(superuser.ConnectionString)
        {
            Username = "app_user",
            Password = "pw",
        };

        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT set_config('app.secret', 'visible', false)";
            await cmd.ExecuteNonQueryAsync();
        }

        // Under RLS, app_user sees 0 contracts (both rows have secret = 'hidden').
        await using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT count(*) FROM sec.contract";
            var visible = (long)(await check.ExecuteScalarAsync())!;

            await Assert.That(visible).IsEqualTo(0L);
        }

        // Deleting Lead 10 and Account 1 still nulls row 101 and deletes row 100 despite FORCE RLS.
        await using (var delLead = conn.CreateCommand())
        {
            delLead.CommandText = "DELETE FROM sec.lead WHERE id = 10";
            await Assert.That(await delLead.ExecuteNonQueryAsync()).IsEqualTo(1);
        }

        await using (var delAccount = conn.CreateCommand())
        {
            delAccount.CommandText = "DELETE FROM sec.account WHERE id = 1";
            await Assert.That(await delAccount.ExecuteNonQueryAsync()).IsEqualTo(1);
        }

        var remaining = await superuser.RowsAsync(
            "SELECT id || ':' || account_id || ':' || coalesce(lead_id::text, '-') FROM sec.contract ORDER BY id"
        );

        await Assert.That(remaining).IsEquivalentTo(["101:2:-"]);
    }

    [Test]
    public async Task PostgreSql_foreign_key_recreation_lock_modes_match_documentation()
    {
        await using var db = await AppliedDatabase.CreateAsync();

        await db.ExecuteAsync(
            """
            CREATE SCHEMA lk;
            CREATE TABLE lk.account (id integer PRIMARY KEY);
            CREATE TABLE lk.contract (
                id integer PRIMARY KEY,
                account_id integer NOT NULL,
                CONSTRAINT contract_account_id_fkey FOREIGN KEY (account_id) REFERENCES lk.account (id)
            );
            """
        );

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();

        // 1. DROP CONSTRAINT takes AccessExclusiveLock on referencing and referenced tables.
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await using (var drop = conn.CreateCommand())
            {
                drop.Transaction = tx;

                drop.CommandText =
                    "ALTER TABLE lk.contract DROP CONSTRAINT contract_account_id_fkey";

                await drop.ExecuteNonQueryAsync();
            }

            var dropLocks = await LocksInTransactionAsync(conn, tx, "lk");

            await Assert.That(dropLocks).Contains("contract:AccessExclusiveLock");

            await tx.CommitAsync();
        }

        // 2. ADD CONSTRAINT ... FOREIGN KEY (validating existing rows) takes ShareRowExclusiveLock on both tables.
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await using (var add = conn.CreateCommand())
            {
                add.Transaction = tx;

                add.CommandText =
                    "ALTER TABLE lk.contract ADD CONSTRAINT contract_account_id_fkey "
                    + "FOREIGN KEY (account_id) REFERENCES lk.account (id) ON DELETE CASCADE";

                await add.ExecuteNonQueryAsync();
            }

            var addLocks = await LocksInTransactionAsync(conn, tx, "lk");

            await Assert.That(addLocks).Contains("contract:ShareRowExclusiveLock");
            await Assert.That(addLocks).Contains("account:ShareRowExclusiveLock");

            await tx.CommitAsync();
        }
    }

    private static async Task<List<string>> LocksInTransactionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string schema
    )
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;

        cmd.CommandText =
            "SELECT c.relname || ':' || l.mode "
            + "FROM pg_locks l "
            + "JOIN pg_class c ON c.oid = l.relation "
            + "JOIN pg_namespace n ON n.oid = c.relnamespace "
            + "WHERE l.pid = pg_backend_pid() AND n.nspname = $1";

        cmd.Parameters.AddWithValue(schema);

        var locks = new List<string>();

        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            locks.Add(reader.GetString(0));
        }

        return locks;
    }

    private static async Task ExecutePostgresAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> QueryPostgresAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        var rows = new List<string>();

        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task ExecuteSqliteAsync(string connectionString, string sql)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> QuerySqliteAsync(string connectionString, string sql)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        var rows = new List<string>();

        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(reader.FieldCount - 1));
        }

        return rows;
    }

    private static string Shown(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";
}
