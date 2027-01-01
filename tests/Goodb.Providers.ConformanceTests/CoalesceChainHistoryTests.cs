using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #409: a database that a version before it made has one <c>COALESCE</c> inside another for a chain of <c>??</c>, and is
/// the one of the migrations: nothing is made again, and nothing is asked of anybody. The SQL here is what that version
/// wrote, and no change of a renderer may be answered by changing it.
/// </summary>
public sealed class CoalesceChainHistoryTests
{
    private static readonly string[] Files =
    [
        """
            create module shop
            create session tenant: Int
            create entity Sale {
              id: Int @primary; tenant: Int?; a: Int?; b: Int?; c: Int; big: Long?; ratio: Double?; single: Float?; price: Decimal?; name: String(20)?; note: String?; mail: String? @postgres::column_type("varchar(40)"); title: String
              rules {
                index((a ?? b ?? c), name: "by_chain")
                index(((a ?? b) ?? c) desc, id, name: "by_grouped")
                index((big ?? a ?? 0), name: "by_widened")
                index((price ?? a ?? b ?? 1), name: "by_decimal")
                index((ratio ?? a ?? b ?? 1), name: "by_double")
                index((ratio ?? (single ?? a)), name: "by_single")
                unique((title ?? name ?? "none"), id, name: "one_title")
                unique(title, where: (note ?? name ?? "none") != "gone" && (big ?? a ?? 0) > 0, name: "live_title")
                check((a ?? b ?? 0) >= 0, name: "chain_check")
                check((ratio ?? a ?? 1.5) < 100.0, name: "real_check")
                check((mail ?? note ?? "x") != "nobody", name: "mail_check")
                postgres::policy((tenant ?? a ?? 1) == session.tenant)
              }
            }
            create entity Mark { id: Int @primary; a: Int?; b: Int?; c: Int; rules { index((a ?? b ?? c), name: "mark_chain") } }
            """,
        """
            module shop
            create view Seen { from m in Mark where (m.a ?? m.b ?? m.c) > 0 select { m.id; moment = m.a ?? (m.b ?? m.c) } }
            create view Named { from s in Sale select { s.id; mail = s.mail ?? s.note ?? "x"; low = s.mail ?? lower(s.note) ?? s.title; big = s.big ?? s.a ?? length(s.title) } }
            update Sale s where (s.mail ?? s.note ?? "x") != "y" set { s.mail = s.mail ?? lower(s.note) ?? "z" }
            update Mark m where m.id > 0 set { m.a = m.a ?? m.b ?? 5 }
            """,
        """
            module shop
            create @materialized view Kept { from m in Mark select { m.id; moment = (m.a ?? m.b) ?? m.c } }
            """,
    ];

    private static readonly string[] RanOnPostgreSql =
    [
        """
            CREATE SCHEMA IF NOT EXISTS "shop";
            CREATE TABLE "shop"."sale" ("id" integer NOT NULL PRIMARY KEY, "tenant" integer, "a" integer, "b" integer, "c" integer NOT NULL, "big" bigint, "ratio" double precision, "single" real, "price" numeric, "name" varchar(20), "note" text, "mail" varchar(40), "title" text NOT NULL, CONSTRAINT "chain_check" CHECK (( COALESCE( "a" , COALESCE( "b" , 0 ) ) ) >= 0), CONSTRAINT "real_check" CHECK (( COALESCE( "ratio" , COALESCE( "a" , 1.5 ) ) ) < 100.0), CONSTRAINT "mail_check" CHECK (( COALESCE( "mail" , CAST(COALESCE( "note" , 'x' ) AS varchar) ) ) <> 'nobody'));
            CREATE INDEX "by_chain" ON "shop"."sale" ((COALESCE("a", (COALESCE("b", "c")))));
            CREATE INDEX "by_grouped" ON "shop"."sale" ((COALESCE((COALESCE("a", "b")), "c")) DESC, "id");
            CREATE INDEX "by_widened" ON "shop"."sale" ((COALESCE("big", CAST((COALESCE("a", 0)) AS bigint))));
            CREATE INDEX "by_decimal" ON "shop"."sale" ((COALESCE("price", CAST((COALESCE("a", (COALESCE("b", 1)))) AS numeric))));
            CREATE INDEX "by_double" ON "shop"."sale" ((COALESCE("ratio", CAST((COALESCE("a", (COALESCE("b", 1)))) AS double precision))));
            CREATE INDEX "by_single" ON "shop"."sale" ((COALESCE("ratio", CAST((COALESCE("single", CAST("a" AS real))) AS double precision))));
            CREATE UNIQUE INDEX "one_title" ON "shop"."sale" ((COALESCE("title"::varchar, (COALESCE("name", 'none'::text::varchar)))), "id");
            CREATE UNIQUE INDEX "live_title" ON "shop"."sale" ("title") WHERE ( COALESCE( "note"::varchar , COALESCE( "name" , 'none' ) ) ) <> 'gone' AND ( COALESCE( "big" , COALESCE( "a" , 0 ) ) ) > 0;
            ALTER TABLE "shop"."sale" ENABLE ROW LEVEL SECURITY;
            CREATE POLICY "sale_policy" ON "shop"."sale" USING (( COALESCE( "tenant" , COALESCE( "a" , 1 ) ) ) = (SELECT NULLIF(current_setting('shop.tenant', true), '')::integer)) WITH CHECK (( COALESCE( "tenant" , COALESCE( "a" , 1 ) ) ) = (SELECT NULLIF(current_setting('shop.tenant', true), '')::integer));
            COMMENT ON POLICY "sale_policy" ON "shop"."sale" IS 'goodb: ( COALESCE( "tenant" , COALESCE( "a" , 1 ) ) ) = (SELECT NULLIF(current_setting(''shop.tenant'', true), '''')::integer)';
            CREATE TABLE "shop"."mark" ("id" integer NOT NULL PRIMARY KEY, "a" integer, "b" integer, "c" integer NOT NULL);
            CREATE INDEX "mark_chain" ON "shop"."mark" ((COALESCE("a", (COALESCE("b", "c")))));
            """,
        """
            CREATE VIEW "shop"."named" ("id", "mail", "low", "big") WITH (security_invoker = true) AS SELECT "s"."id", CAST(COALESCE("s"."mail", CAST(COALESCE("s"."note", 'x'::text) AS varchar)) AS text) AS "__r1", CAST(COALESCE("s"."mail", CAST(COALESCE(lower("s"."note"), "s"."title") AS varchar)) AS text) AS "__r2", COALESCE("s"."big", CAST(COALESCE("s"."a", length("s"."title")) AS bigint)) FROM "shop"."sale" "s";
            CREATE VIEW "shop"."seen" ("id", "moment") WITH (security_invoker = true) AS SELECT "m"."id", COALESCE("m"."a", (COALESCE("m"."b", "m"."c"))) FROM "shop"."mark" "m" WHERE (COALESCE("m"."a", COALESCE("m"."b", "m"."c"))) > '0'::integer;
            UPDATE "shop"."sale" SET "mail" = COALESCE("mail", CAST(COALESCE(lower("note"), 'z'::text) AS varchar)) WHERE (COALESCE("mail", CAST(COALESCE("note", 'x'::text) AS varchar))) <> 'y'::text::varchar;
            UPDATE "shop"."mark" SET "a" = COALESCE("a", COALESCE("b", '5'::integer)) WHERE "id" > '0'::integer;
            """,
        """
            CREATE MATERIALIZED VIEW "shop"."kept" ("id", "moment") AS SELECT "m"."id", COALESCE((COALESCE("m"."a", "m"."b")), "m"."c") FROM "shop"."mark" "m" WITH DATA;
            """,
    ];

    private static readonly string[] RanOnSqlite =
    [
        """
            CREATE TABLE "shop.sale" ("id" INTEGER NOT NULL PRIMARY KEY, "tenant" INTEGER, "a" INTEGER, "b" INTEGER, "c" INTEGER NOT NULL, "big" INTEGER, "ratio" REAL, "single" REAL, "price" TEXT COLLATE goodb_decimal, "name" TEXT, "note" TEXT, "mail" TEXT, "title" TEXT NOT NULL, CONSTRAINT "sale_name_size" CHECK (length("name") <= 20), CONSTRAINT "chain_check" CHECK (( COALESCE( "a" , COALESCE( "b" , 0 ) ) ) >= 0), CONSTRAINT "real_check" CHECK (( CAST( COALESCE( "ratio" , CAST( COALESCE( "a" , 1.5 ) AS REAL ) ) AS REAL ) ) < 100.0), CONSTRAINT "mail_check" CHECK (( COALESCE( "mail" , COALESCE( "note" , 'x' ) ) ) <> 'nobody'));
            CREATE INDEX "by_chain" ON "shop.sale" ((COALESCE("a", (COALESCE("b", "c")))));
            CREATE INDEX "by_grouped" ON "shop.sale" ((COALESCE((COALESCE("a", "b")), "c")) DESC, "id");
            CREATE INDEX "by_widened" ON "shop.sale" ((COALESCE("big", (COALESCE("a", 0)))));
            CREATE INDEX "by_decimal" ON "shop.sale" ((COALESCE("price", CAST((COALESCE("a", (COALESCE("b", 1)))) AS TEXT)) COLLATE goodb_decimal));
            CREATE INDEX "by_double" ON "shop.sale" ((COALESCE("ratio", CAST((COALESCE("a", (COALESCE("b", 1)))) AS REAL))));
            CREATE INDEX "by_single" ON "shop.sale" ((COALESCE("ratio", (COALESCE("single", goodb_single("a"))))));
            CREATE UNIQUE INDEX "one_title" ON "shop.sale" ((COALESCE("title", (COALESCE("name", 'none')))), "id");
            CREATE UNIQUE INDEX "live_title" ON "shop.sale" ("title") WHERE ( COALESCE( "note" , COALESCE( "name" , 'none' ) ) ) <> 'gone' AND ( COALESCE( "big" , COALESCE( "a" , 0 ) ) ) > 0;
            CREATE TABLE "shop.mark" ("id" INTEGER NOT NULL PRIMARY KEY, "a" INTEGER, "b" INTEGER, "c" INTEGER NOT NULL);
            CREATE INDEX "mark_chain" ON "shop.mark" ((COALESCE("a", (COALESCE("b", "c")))));
            """,
        """
            CREATE VIEW "shop.named" ("id", "mail", "low", "big") AS SELECT "s"."id", COALESCE("s"."mail", COALESCE("s"."note", 'x')), COALESCE("s"."mail", COALESCE(lower("s"."note"), "s"."title")), COALESCE("s"."big", COALESCE("s"."a", length("s"."title"))) FROM "shop.sale" "s";
            SELECT "id", "mail", "low", "big" FROM "shop.named" LIMIT 0;
            CREATE VIEW "shop.seen" ("id", "moment") AS SELECT "m"."id", COALESCE("m"."a", (COALESCE("m"."b", "m"."c"))) FROM "shop.mark" "m" WHERE (COALESCE("m"."a", COALESCE("m"."b", "m"."c"))) > 0;
            SELECT "id", "moment" FROM "shop.seen" LIMIT 0;
            UPDATE "shop.sale" SET "mail" = COALESCE("mail", COALESCE(lower("note"), 'z')) WHERE (COALESCE("mail", COALESCE("note", 'x'))) <> 'y';
            UPDATE "shop.mark" SET "a" = COALESCE("a", COALESCE("b", 5)) WHERE "id" > 0;
            """,
        """
            CREATE VIEW "shop.kept" ("id", "moment") AS SELECT "m"."id", COALESCE((COALESCE("m"."a", "m"."b")), "m"."c") FROM "shop.mark" "m";
            SELECT "id", "moment" FROM "shop.kept" LIMIT 0;
            """,
    ];

    private const string Changed = """
        module shop
        alter entity Sale {
          remove check(name: "chain_check")
          remove index(name: "by_chain")
          remove index(name: "one_title")
          alter title: String?
        }
        drop view Seen
        """;

    private const string OneLink = "COALESCE(a, COALESCE(b, c))";

    [Test]
    public async Task Status_finds_nothing_to_say_of_it_on_postgresql()
    {
        await using var database = await OlderPostgreSqlAsync();

        await SaysNothingAsync(await IndexDrift.StatusAsync(database, Files));
    }

    [Test]
    public async Task Status_finds_nothing_to_say_of_it_on_sqlite()
    {
        await using var database = await OlderSqliteAsync();

        await SaysNothingAsync(await IndexDrift.StatusAsync(database, Files));
    }

    [Test]
    public async Task Baseline_takes_it_on_both_databases()
    {
        await using var postgres = await OlderPostgreSqlAsync();
        await using var sqlite = await OlderSqliteAsync();
        await postgres.ExecuteAsync("DROP SCHEMA goodb CASCADE");
        await sqlite.ExecuteAsync("DROP TABLE goodb_migration_history");

        await IsBaselineAsync(LanguageMigrations.Directory(Files), postgres.DataSource);
        await IsBaselineAsync(LanguageMigrations.SqliteDirectory(Files), sqlite.DataSource);

        await SaysNothingAsync(await IndexDrift.StatusAsync(postgres, Files));
        await SaysNothingAsync(await IndexDrift.StatusAsync(sqlite, Files));
    }

    // On SQLite a table whose column changes is made again, once its checks are known to be those of the migrations.
    [Test]
    public async Task The_next_migration_changes_and_removes_what_it_says_alone()
    {
        string[] all = [.. Files, Changed];
        await using var postgres = await OlderPostgreSqlAsync();
        await using var sqlite = await OlderSqliteAsync();

        var onPostgreSql = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(all)
        );

        await Assert.That(onPostgreSql.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(all);

        await SaysNothingAsync(await IndexDrift.StatusAsync(postgres, all));
        await SaysNothingAsync(await IndexDrift.StatusAsync(sqlite, all));

        // The index that nobody spoke of is the one that was there.
        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT pg_get_indexdef('shop.mark_chain'::regclass, 1, false)"
                )
            )
            .IsEquivalentTo([OneLink]);

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT count(*) FROM pg_class WHERE relname IN ('by_chain', 'one_title', 'seen')"
                )
            )
            .IsEquivalentTo(["0"]);
    }

    // The index of before is not searched by the SQL of now, and nobody makes it again unasked.
    [Test]
    public async Task Two_migrations_make_an_index_again_with_one_coalesce()
    {
        string[] all =
        [
            .. Files,
            "module shop; alter entity Mark { remove index(name: \"mark_chain\") }",
            "module shop; alter entity Mark { add index((a ?? b ?? c), name: \"mark_chain\") }",
        ];

        await using var postgres = await OlderPostgreSqlAsync();
        await using var sqlite = await OlderSqliteAsync();

        var onPostgreSql = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(all)
        );

        await Assert.That(onPostgreSql.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(all);

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT pg_get_indexdef('shop.mark_chain'::regclass, 1, false)"
                )
            )
            .IsEquivalentTo(["COALESCE(a, b, c)"]);

        await Assert
            .That(
                (await sqlite.TableSqlAsync("mark_chain")).Contains("COALESCE(\"a\", \"b\", \"c\")")
            )
            .IsTrue();

        await SaysNothingAsync(await IndexDrift.StatusAsync(postgres, all));
        await SaysNothingAsync(await IndexDrift.StatusAsync(sqlite, all));
    }

    [Test]
    public async Task A_converted_file_is_proved_by_what_it_wrote_on_both_databases()
    {
        await using var postgres = await OlderPostgreSqlAsync();
        await using var sqlite = await OlderSqliteAsync();
        const string forget = " SET hash = 'sha256:' || {0} WHERE name IN ('m1', 'm2')";

        await postgres.ExecuteAsync(
            "UPDATE goodb.migration_history" + forget.Replace("{0}", "repeat('0', 64)")
        );

        await sqlite.ExecuteAsync(
            "UPDATE goodb_migration_history" + forget.Replace("{0}", $"'{new string('0', 64)}'")
        );

        var onPostgreSql = await new ConvertedMigrationRecorder(
            LanguageMigrations.Directory(Files),
            postgres.DataSource
        ).MarkConvertedAsync([]);

        var onSqlite = await new ConvertedMigrationRecorder(
            LanguageMigrations.SqliteDirectory(Files),
            sqlite.DataSource,
            emptyDatabase: SqliteAppliedDatabase.EmptyInMemory
        ).MarkConvertedAsync([]);

        await Assert.That(onPostgreSql.Refusal?.Message).IsNull();
        await Assert.That(onSqlite.Refusal?.Message).IsNull();
        await Assert.That(onPostgreSql.Migrations).IsEquivalentTo(["0001_m1", "0002_m2"]);
        await Assert.That(onSqlite.Migrations).IsEquivalentTo(["0001_m1", "0002_m2"]);
    }

    [Test]
    [Arguments("COALESCE(a, b, c, 0)")]
    [Arguments("COALESCE(b, COALESCE(a, c))")]
    public async Task An_index_over_another_chain_is_still_another_one(string key)
    {
        await using var postgres = await OlderPostgreSqlAsync();
        await using var sqlite = await OlderSqliteAsync();

        await postgres.ExecuteAsync(
            $"DROP INDEX shop.mark_chain; CREATE INDEX mark_chain ON shop.mark (({key}))"
        );

        await sqlite.ExecuteAsync(
            $"DROP INDEX mark_chain; CREATE INDEX mark_chain ON \"shop.mark\" (({key}))"
        );

        var onPostgreSql = await IndexDrift.StatusAsync(postgres, Files);
        var onSqlite = await IndexDrift.StatusAsync(sqlite, Files);

        await Assert.That(onPostgreSql.Divergences.Single().Message).Contains("\"mark_chain\"");
        await Assert.That(onSqlite.Divergences.Single().Message).Contains("\"mark_chain\"");
    }

    private static async Task SaysNothingAsync(MigrationStatus status)
    {
        await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task IsBaselineAsync(PreparedDirectory files, IDataSource dataSource)
    {
        var report = await new MigrationRecorder(
            files,
            dataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync(Files.Length);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(report.Notes)
            .IsEquivalentTo(["The data statements of 0002_m2 did not run."]);
    }

    // The history of this version, with the SQL and the objects of the one before.
    private static async Task<AppliedDatabase> OlderPostgreSqlAsync()
    {
        var database = await AppliedDatabase.CreateAsync();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(Files)
        );

        await Assert.That(applied.Refusal?.Message).IsNull();
        await database.ExecuteAsync("DROP SCHEMA shop CASCADE");

        for (var i = 0; i < RanOnPostgreSql.Length; i++)
        {
            await database.ExecuteAsync(RanOnPostgreSql[i]);

            await database.ExecuteAsync(
                $"UPDATE goodb.migration_history SET sql = '{RanOnPostgreSql[i].Replace("'", "''")}' "
                    + $"WHERE name = 'm{i + 1}'"
            );
        }

        return database;
    }

    private static async Task<SqliteAppliedDatabase> OlderSqliteAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Files);

        await database.ExecuteAsync(
            "DROP VIEW \"shop.kept\"; DROP VIEW \"shop.seen\"; DROP VIEW \"shop.named\"; DROP TABLE \"shop.sale\"; DROP TABLE \"shop.mark\""
        );

        for (var i = 0; i < RanOnSqlite.Length; i++)
        {
            await database.ExecuteAsync(RanOnSqlite[i]);

            await database.ExecuteAsync(
                $"UPDATE goodb_migration_history SET sql = '{RanOnSqlite[i].Replace("'", "''")}' "
                    + $"WHERE name = 'm{i + 1}'"
            );
        }

        return database;
    }
}
