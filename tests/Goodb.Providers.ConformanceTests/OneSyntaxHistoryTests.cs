using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 105, FR-024: the files of a history that the version before 105 applied, converted to the one syntax, are recorded again with
/// <c>mark --converted</c>, and nothing is left to do. The SQL here is what that version wrote for <c>std::now()</c>,
/// <c>session::tenant_id</c>, the methods of a text and <c>nulls: same</c> (101), and no change of a renderer may be answered by changing it.
/// </summary>
public sealed class OneSyntaxHistoryTests
{
    private static readonly string[] Converted =
    [
        """
            create module app
            create session tenant_id: Int
            create function lower(value: String): String = "lower"
            create entity Post {
              id: Int @primary
              tenant: Int @default(session.tenant_id)
              title: String
              note: String?
              tags: Set<String>
              names: Map<String, String>
              at: DateTime @default(now())
              rules {
                postgres::policy(tenant == session.tenant_id)
                index(lower(title))
              }
            }
            create entity Mark { id: Int @primary; name: String }
            insert Mark m { m.id = 1; m.name = "Ab" }
            """,
        """
            module app
            alter entity Mark { add at: DateTime? }
            update Mark m where contains(m.name, "A") set { m.at = now() }
            create view Found {
              from m in Mark
              where starts_with(upper(trim(m.name)), "A") && !contains(m.name, "z") && ends_with(m.name, "b") && m.at < now()
              select { m.id; size = length(m.name); low = std.lower(m.name) }
            }
            create view Long { from m in Mark where length(m.name) > 3 select { m.id } }
            """,
        """
            module app
            create entity Shelf { id: Int @primary; shop: Int; code: String?; rules { unique(shop, code, distinct_nulls: false) } }
            alter entity Post { add unique(note, distinct_nulls: false, where: id > 1, name: "one_note") }
            """,
    ];

    private static readonly string[] RanOnPostgreSql =
    [
        """
            CREATE SCHEMA IF NOT EXISTS "app";
            CREATE TABLE "app"."post" ("id" integer NOT NULL PRIMARY KEY, "tenant" integer NOT NULL DEFAULT NULLIF(current_setting('app.tenant_id', true), '')::integer, "title" text NOT NULL, "note" text, "tags" text[] NOT NULL DEFAULT '{}', "names" jsonb NOT NULL DEFAULT '{}', "at" timestamptz NOT NULL DEFAULT now());
            CREATE INDEX "post_lower_title_idx" ON "app"."post" ("lower"(CAST("title" AS text)));
            ALTER TABLE "app"."post" ENABLE ROW LEVEL SECURITY;
            CREATE POLICY "post_policy" ON "app"."post" USING ("tenant" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::integer)) WITH CHECK ("tenant" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::integer));
            COMMENT ON POLICY "post_policy" ON "app"."post" IS 'goodb: "tenant" = (SELECT NULLIF(current_setting(''app.tenant_id'', true), '''')::integer)';
            CREATE TABLE "app"."mark" ("id" integer NOT NULL PRIMARY KEY, "name" text NOT NULL);
            INSERT INTO "app"."mark" ("id", "name") VALUES ('1'::integer, 'Ab'::text);
            """,
        """
            ALTER TABLE "app"."mark" ADD COLUMN "at" timestamptz;
            UPDATE "app"."mark" SET "at" = now() WHERE (strpos("name", 'A'::text) > 0);
            CREATE VIEW "app"."found" ("id", "size", "low") WITH (security_invoker = true) AS SELECT "m"."id", length("m"."name"), lower("m"."name") FROM "app"."mark" "m" WHERE starts_with(upper(btrim("m"."name", E'\t\n\u000b\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000')), 'A'::text) AND NOT (strpos("m"."name", 'z'::text) > 0) AND starts_with(reverse("m"."name"), reverse('b'::text)) AND "m"."at" < now();
            CREATE VIEW "app"."long" ("id") WITH (security_invoker = true) AS SELECT "m"."id" FROM "app"."mark" "m" WHERE length("m"."name") > '3'::integer;
            """,
        """
            CREATE TABLE "app"."shelf" ("id" integer NOT NULL PRIMARY KEY, "shop" integer NOT NULL, "code" text);
            CREATE UNIQUE INDEX "shelf_shop_code_key" ON "app"."shelf" ("shop", "code") NULLS NOT DISTINCT;
            CREATE UNIQUE INDEX "one_note" ON "app"."post" ("note") NULLS NOT DISTINCT WHERE "id" > 1;
            """,
    ];

    private static readonly string[] RanOnSqlite =
    [
        """
            CREATE TABLE "app.post" ("id" INTEGER NOT NULL PRIMARY KEY, "tenant" INTEGER NOT NULL, "title" TEXT NOT NULL, "note" TEXT, "tags" TEXT NOT NULL DEFAULT '[]', "names" TEXT NOT NULL DEFAULT '{}', "at" TEXT NOT NULL DEFAULT (strftime('%Y-%m-%d %H:%M:%f000', 'now')));
            CREATE INDEX "app.post_lower_title_idx" ON "app.post" ("lower"("title"));
            CREATE TABLE "app.mark" ("id" INTEGER NOT NULL PRIMARY KEY, "name" TEXT NOT NULL);
            INSERT INTO "app.mark" ("id", "name") VALUES (1, 'Ab');
            """,
        """
            ALTER TABLE "app.mark" ADD COLUMN "at" TEXT;
            UPDATE "app.mark" SET "at" = strftime('%Y-%m-%d %H:%M:%f000', 'now') WHERE (instr("name", 'A') > 0);
            CREATE VIEW "app.found" ("id", "size", "low") AS SELECT "m"."id", length("m"."name"), lower("m"."name") FROM "app.mark" "m" WHERE (instr(upper(trim("m"."name", char(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288))), 'A') = 1) AND NOT (instr("m"."name", 'z') > 0) AND (SELECT substr("v", length("v") - length("s") + 1) = "s" FROM (SELECT "m"."name" AS "v", 'b' AS "s") AS "__end") AND "m"."at" < strftime('%Y-%m-%d %H:%M:%f000', 'now');
            SELECT "id", "size", "low" FROM "app.found" LIMIT 0;
            CREATE VIEW "app.long" ("id") AS SELECT "m"."id" FROM "app.mark" "m" WHERE length("m"."name") > 3;
            SELECT "id" FROM "app.long" LIMIT 0;
            """,
        """
            CREATE TABLE "app.shelf" ("id" INTEGER NOT NULL PRIMARY KEY, "shop" INTEGER NOT NULL, "code" TEXT);
            CREATE UNIQUE INDEX "app.shelf_shop_code_key" ON "app.shelf" ("shop", ifnull("code", ''), "code" IS NULL);
            CREATE UNIQUE INDEX "one_note" ON "app.post" (ifnull("note", ''), "note" IS NULL) WHERE "id" > 1;
            """,
    ];

    [Test]
    public async Task A_converted_history_is_recorded_again_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(Converted)
        );

        await Assert.That(applied.Refusal?.Message).IsNull();

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        for (var i = 0; i < RanOnPostgreSql.Length; i++)
        {
            await using var command = new NpgsqlCommand(
                "UPDATE goodb.migration_history SET hash = 'sha256:' || repeat('0', 64), sql = $1 WHERE name = $2",
                connection
            );
            command.Parameters.Add(new NpgsqlParameter { Value = RanOnPostgreSql[i] });
            command.Parameters.Add(new NpgsqlParameter { Value = $"m{i + 1}" });

            await Assert.That(await command.ExecuteNonQueryAsync()).IsEqualTo(1);
        }

        var directory = LanguageMigrations.Directory(Converted);
        var report = await new MigrationRecorder(
            directory,
            database.DataSource,
            "2"
        ).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_m1", "0002_m2", "0003_m3"]);

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
    }

    [Test]
    public async Task A_converted_history_is_recorded_again_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Converted);

        for (var i = 0; i < RanOnSqlite.Length; i++)
        {
            await database.ExecuteAsync(
                $"UPDATE goodb_migration_history SET hash = 'sha256:{new string('0', 64)}', "
                    + $"sql = '{RanOnSqlite[i].Replace("'", "''")}' WHERE name = 'm{i + 1}'"
            );
        }

        var directory = LanguageMigrations.SqliteDirectory(Converted);
        var report = await new MigrationRecorder(
            directory,
            database.DataSource,
            "2",
            emptyDatabase: () =>
                GoodbSqlite.CreateDataSource(
                    $"Data Source=empty_{Guid.NewGuid():N};Mode=Memory;Cache=Shared"
                )
        ).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_m1", "0002_m2", "0003_m3"]);

        var status = await new MigrationStatusReader(
            directory.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
    }
}
