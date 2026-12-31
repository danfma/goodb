using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Migrations of checks written in SQL (061) over members that another feature gives a type: a C# type of the user (045),
/// a type of the database (044), Bytes (054), and a table with a policy (041).
/// </summary>
public sealed class TypedCheckMigrationConformanceTests
{
    private const string Plain = """
        module moved
        scalar Mail extending String
        entity Item {
          id: Int @primary
          mail: Mail
            @check("length(mail) > 5", language: "sql", name: "item_mail")
            @check(mail != "root@example.org", name: "item_not_root")
        }
        """;

    private const string Typed = """
        module moved
        entity Item {
          id: Int @primary
          code: String @postgres::column_type("varchar(8)")
            @check("length(code) = 3", language: "sql", name: "item_code")
          digest: Bytes
            @check("length(digest) = 4", language: "sql", name: "item_digest")
            @postgres::check("octet_length(digest) = 4", language: "sql", name: "item_octets")
            @sqlite::check("typeof(digest) = 'blob'", language: "sql", name: "item_blob")
          amount: Int
        }
        """;

    // What ORM132 advises for a check that reads a part of a date or of a moment (#246).
    private const string Parts = """
        module moved
        entity Item {
          id: Int @primary
          day: Date
          at: DateTime
          rules {
            postgres::index(at, where: "extract(year from day) > 2000", language: "sql", name: "item_recent")
            postgres::check("extract(year from day) > 2000", language: "sql", name: "item_day")
            sqlite::check("day > '2000-12-31'", language: "sql", name: "item_day")
            postgres::check("extract(year from at at time zone 'UTC') > 2000", language: "sql", name: "item_at")
          }
        }
        """;

    [Test]
    public async Task Checks_in_SQL_over_the_parts_of_a_date_and_of_a_moment_hold()
    {
        using var project = new AuthoredProject();
        project.Create(Parts);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        await databases.TakesAsync(
            "INSERT INTO ITEM VALUES (1, '2001-01-01', '2001-01-01 00:00:00+00')"
        );

        await databases.RefusesAsync(
            "item_day",
            "INSERT INTO ITEM VALUES (2, '2000-12-31', '2001-01-01 00:00:00+00')"
        );

        await databases.PostgreSqlAloneRefusesAsync(
            "item_at",
            "INSERT INTO ITEM VALUES (3, '2001-01-01', '2001-01-01 00:00:00+03')"
        );
    }

    [Test]
    public async Task A_type_of_the_user_changes_nothing_that_a_check_says()
    {
        var typed = Plain.Replace(
            "scalar Mail extending String",
            "scalar Mail extending String @csharp(\"Domain.Email\", converter: \"App.EmailConverter\")"
        );

        using var project = new AuthoredProject();
        var written = project.Create(typed);

        await Assert.That(written).DoesNotContain("Domain.Email");
        await Assert.That(written).DoesNotContain("App.EmailConverter");
        await Assert.That(project.Create(Plain)).IsEqualTo(string.Empty);
        await Assert.That(project.Create(typed)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'ada@example.org')");
        await databases.RefusesAsync("item_mail", "INSERT INTO ITEM VALUES (2, 'a@b.c')");

        await databases.RefusesAsync(
            "item_not_root",
            "INSERT INTO ITEM VALUES (3, 'root@example.org')"
        );
    }

    [Test]
    public async Task Checks_over_a_column_type_and_bytes_are_created_and_replayed()
    {
        using var project = new AuthoredProject();
        project.Create(Typed);

        await Assert.That(project.Create(Typed)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await TakesAsync(databases, 1, "abc", "01020304");

        await RefusesAsync(databases, "item_code", 2, "abcd", "01020304");
        await RefusesAsync(databases, "item_digest", 3, "abc", "0102");
    }

    // A new default has SQLite build the table again.
    [Test]
    public async Task A_table_with_bytes_that_SQLite_builds_again_keeps_its_rows_and_checks()
    {
        using var project = new AuthoredProject();
        project.Create(Typed);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await TakesAsync(databases, 1, "abc", "01020304");

        project.Create(Typed.Replace("amount: Int", "amount: Int @default(1)"));
        await databases.ApplyAsync(project);

        await TakesAsync(databases, 2, "abc", "05060708");
        await RefusesAsync(databases, "item_digest", 3, "abc", "0102");
    }

    [Test]
    public async Task A_column_that_takes_the_type_of_its_value_keeps_the_check_that_names_it()
    {
        const string InText = """
            create module moved
            create entity Item {
              id: Int @primary
              other: Uuid @postgres::column_type("text")
                @postgres::check("length(other::text) = 36", language: "sql", name: "item_other")
            }
            """;

        const string Native = """
            module moved
            alter entity Item {
              alter other: Uuid @postgres::check("length(other::text) = 36", language: "sql", name: "item_other")
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new Goodb.Migrations.Applying.MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(InText), allowDestructive: true);

        var report = await applier.ApplyAsync(Directory(InText, Native), allowDestructive: true);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT format_type(atttypid, NULL) || ' ' || (SELECT count(*) FROM pg_constraint "
                        + "WHERE conname = 'item_other') FROM pg_attribute "
                        + "WHERE attrelid = 'moved.item'::regclass AND attname = 'other'"
                )
            )
            .IsEquivalentTo(["uuid 1"]);
    }

    [Test]
    public async Task A_table_with_a_policy_takes_its_checks()
    {
        const string Schema = """
            module moved
            session tenant_id: Int
            entity Item { id: Int @primary; tenant_id: Int @default(session::tenant_id); level: Int; rules { postgres::policy(tenant_id == session::tenant_id); check("level > 0", language: "sql", name: "item_level") } }
            """;

        using var project = new AuthoredProject();
        project.Create(Schema);

        await Assert.That(project.Create(Schema)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM (id, tenant_id, level) VALUES (1, 1, 1)");

        await databases.RefusesAsync(
            "item_level",
            "INSERT INTO ITEM (id, tenant_id, level) VALUES (2, 1, 0)"
        );

        project.Create(Schema.Replace("level > 0", "level > 1"));
        await databases.TakesAsync("UPDATE ITEM SET level = 2");
        await databases.ApplyAsync(project);

        await databases.RefusesAsync(
            "item_level",
            "INSERT INTO ITEM (id, tenant_id, level) VALUES (3, 1, 1)"
        );
    }

    // A literal of bytes is written differently in each database.
    private static async Task TakesAsync(BothAsync databases, int id, string code, string hex)
    {
        await databases.PostgreSql.ExecuteAsync(
            $"INSERT INTO moved.item VALUES ({id}, '{code}', '\\x{hex}', 0)"
        );

        await databases.Sqlite.ExecuteAsync(
            $"INSERT INTO \"moved.item\" VALUES ({id}, '{code}', X'{hex}', 0)"
        );
    }

    private static async Task RefusesAsync(
        BothAsync databases,
        string constraint,
        int id,
        string code,
        string hex
    )
    {
        await Assert
            .That(async () =>
                await databases.PostgreSql.ExecuteAsync(
                    $"INSERT INTO moved.item VALUES ({id}, '{code}', '\\x{hex}', 0)"
                )
            )
            .ThrowsException()
            .And.HasMessageContaining(constraint);

        await Assert
            .That(async () =>
                await databases.Sqlite.ExecuteAsync(
                    $"INSERT INTO \"moved.item\" VALUES ({id}, '{code}', X'{hex}', 0)"
                )
            )
            .ThrowsException()
            .And.HasMessageContaining(constraint);
    }
}
