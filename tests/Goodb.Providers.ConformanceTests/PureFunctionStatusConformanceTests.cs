using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 111: what <c>migration status</c> and <c>apply --project</c> say of a <c>@pure</c> function that PostgreSQL has as
/// <c>VOLATILE</c>, and that the line that they give ends it.
/// </summary>
public sealed class PureFunctionStatusConformanceTests
{
    private const string Shop = """
        CREATE SCHEMA shop; CREATE SCHEMA "My Shop";
        CREATE FUNCTION shop.tax(integer) RETURNS integer LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION shop.over(integer) RETURNS integer LANGUAGE sql STABLE AS 'SELECT $1';
        CREATE FUNCTION shop.over(text) RETURNS integer LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION "My Shop"."Tax"(integer, text) RETURNS integer LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION public.plain(integer) RETURNS integer LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION shop.mixed(bigint) RETURNS integer LANGUAGE sql STABLE AS 'SELECT 1';
        CREATE FUNCTION shop.mixed(numeric) RETURNS integer LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION shop.most(integer, VARIADIC integer[]) RETURNS integer LANGUAGE sql AS 'SELECT $1';
        CREATE EXTENSION unaccent;
        """;

    [Test]
    [Arguments("tax(a: Int): Int = \"shop.tax\"", "tax", "shop.tax(integer)")]
    [Arguments("over(a: String): Int = \"shop.over\"", "over", "shop.over(text)")]
    [Arguments(
        "quoted(a: Int, b: String): Int = \"My Shop.Tax\"",
        "quoted",
        "\"My Shop\".\"Tax\"(integer, text)"
    )]
    [Arguments("plain(a: Int): Int = \"plain\"", "plain", "public.plain(integer)")]
    // The database converts the argument, so it is the one of the name that takes as many.
    [Arguments("tax(a: Short): Int = \"shop.tax\"", "tax", "shop.tax(integer)")]
    [Arguments(
        "most(a: Int, b: Int, c: Int): Int = \"shop.most\"",
        "most",
        "shop.most(integer, integer[])"
    )]
    public async Task The_line_that_it_gives_ends_the_warning(
        string declaration,
        string name,
        string signature
    )
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync(Shop);

        var line = $"ALTER FUNCTION {signature} STABLE;";

        await Assert
            .That(await SaidAsync(database, $"@pure function {declaration}"))
            .IsEqualTo(
                $"'sales.{name}' is declared '@pure', and the database has it as VOLATILE. If it changes nothing, run `{line}` in a 'postgres::sql' block of a migration; else remove '@pure'."
            );

        await database.ExecuteAsync(line);
        await Assert.That(await SaidAsync(database, $"@pure function {declaration}")).IsEmpty();
    }

    [Test]
    [Arguments("@pure function folded(a: String): String = \"unaccent\"")]
    [Arguments("@pure function low(a: String): String = \"pg_catalog.lower\"")]
    [Arguments("@pure function over(a: Int): Int = \"shop.over\"")]
    [Arguments("@pure function gone(a: Int): Int = \"shop.gone\"")]
    [Arguments("function tax(a: Int): Int = \"shop.tax\"")]
    public async Task Nothing_is_said_of_another(string declaration)
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync(Shop);

        await Assert.That(await SaidAsync(database, declaration)).IsEmpty();
    }

    [Test]
    public async Task One_of_the_database_itself_has_no_line()
    {
        await using var database = await ExtensionDatabase.CreateAsync();

        await Assert
            .That(await SaidAsync(database, "@pure function new_id(): Uuid = \"gen_random_uuid\""))
            .IsEqualTo(
                "'sales.new_id' is declared '@pure', and the database has it as VOLATILE. Remove '@pure'."
            );
    }

    [Test]
    public async Task Overloads_of_different_marks_cannot_be_told_apart()
    {
        await using var database = await ExtensionDatabase.CreateAsync();
        await database.ExecuteAsync(Shop);

        await Assert
            .That(await SaidAsync(database, "@pure function mixed(a: Int): Int = \"shop.mixed\""))
            .EndsWith("Declare the types that the function has.");
    }

    private static async Task<string> SaidAsync(ExtensionDatabase database, string declaration)
    {
        var project = new SchemaSource[]
        {
            new(
                "schema/app.goql",
                $"module sales\n{declaration}\nentity Sale {{ id: Int @primary }}",
                "snake_case"
            ),
        };

        var status = await new MigrationStatusReader(
            ReadableDirectory
                .From(
                    LanguageMigrations.Files([
                        "create module sales\ncreate entity Sale { id: Int @primary }",
                    ])
                )
                .Directory!,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.Superuser, project);

        return string.Join("\n", status.Warnings);
    }
}
