using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Parsing.Functions;
using Microsoft.Data.Sqlite;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #338: which names PostgreSQL has as syntax alone, asked of the oldest and of the newest server, which of them SQLite
/// has as functions, and what takes the place of <c>coalesce</c> in an index.
/// </summary>
public sealed class PostgreSqlSyntaxFormConformanceTests
{
    private static readonly string[] AlsoFunctions =
    [
        "current_schema",
        "current_user",
        "extract",
        "json_object",
        "normalize",
        "overlay",
        "position",
        "session_user",
        "substring",
        "xmlexists",
    ];

    private static readonly string[] ArgumentLists =
    [
        "",
        "1",
        "1, 2",
        "'a'::text",
        "'a'::text, 'b'::text",
        "'abc'::text, 1, 2",
        "'{}'::jsonb",
        "'{}'::jsonb, '$'::jsonpath",
        "'<a/>'::xml",
        "'<a/>'::xml, '<b/>'::xml",
    ];

    [Test]
    [Arguments("postgres:14-alpine", new string[0])]
    [Arguments("postgres:18-alpine", new[] { "system_user" })]
    public async Task A_quoted_name_is_none_of_what_is_syntax_alone(string image, string[] newer)
    {
        await using var server = new PostgreSqlBuilder(image).Build();
        await server.StartAsync();
        await using var source = NpgsqlDataSource.Create(server.GetConnectionString());
        var found = new List<string>();

        foreach (var name in PostgreSqlSyntaxForms.Names)
        {
            foreach (var called in new[] { $"\"{name}\"", $"\"pg_catalog\".\"{name}\"" })
            {
                foreach (var arguments in ArgumentLists)
                {
                    var state = await StateOfAsync(source, $"SELECT {called}({arguments})");

                    if (state != PostgresErrorCodes.UndefinedFunction)
                    {
                        found.Add($"{called}({arguments}): {state}");
                    }
                }
            }
        }

        await Assert.That(found).IsEmpty();

        // The name of a type, called with one value, is a cast to it.
        await Assert.That(await StateOfAsync(source, "SELECT \"json\"('{}'::text)")).IsNull();

        string[] expected = [.. AlsoFunctions, .. newer];

        await using var command = source.CreateCommand(
            "SELECT DISTINCT proname::text FROM pg_proc WHERE pronamespace = 'pg_catalog'::regnamespace AND proname = ANY($1)"
        );

        command.Parameters.AddWithValue(expected);
        var functions = new List<string>();
        await using var rows = await command.ExecuteReaderAsync();

        while (await rows.ReadAsync())
        {
            functions.Add(rows.GetString(0));
        }

        await Assert.That(functions).IsEquivalentTo(expected);
        await Assert.That(PostgreSqlSyntaxForms.Names.Intersect(expected)).IsEmpty();
    }

    // ORM370 offers 'sqlite::"…"' for these alone.
    [Test]
    public async Task SQLite_has_functions_of_the_names_that_are_said_to_be_of_it()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT name FROM pragma_function_list";
        var functions = new List<string>();
        await using var rows = await command.ExecuteReaderAsync();

        while (await rows.ReadAsync())
        {
            functions.Add(rows.GetString(0));
        }

        await Assert
            .That(
                PostgreSqlSyntaxForms.Names.Intersect(functions, StringComparer.OrdinalIgnoreCase)
            )
            .IsEquivalentTo(PostgreSqlSyntaxForms.NamesOfSqlite);
    }

    // ORM370 offers 'sqlite::"…"' for the other ones as what the application registers.
    [Test]
    public async Task SQLite_calls_a_function_of_the_application_by_each_of_the_other_names()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var called = new List<string>();

        string[] registered =
        [
            .. PostgreSqlSyntaxForms.Names.Except(PostgreSqlSyntaxForms.NamesOfSqlite),
        ];

        foreach (var name in registered)
        {
            connection.CreateFunction(name, (string value) => value + name, isDeterministic: true);
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT \"{name}\"('the ')";

            if (await command.ExecuteScalarAsync() is string given && given == $"the {name}")
            {
                called.Add(name);
            }
        }

        await Assert.That(called).IsEquivalentTo(registered);
    }

    // As the guide says: an index takes no '??', and a function of the database that does it serves.
    [Test]
    public async Task An_index_over_the_first_value_calls_a_function_of_the_database()
    {
        const string created =
            "create module shop; "
            + "create function first_of(a: Int?, b: Int): Int = postgres::\"public.coalesce\", sqlite::\"coalesce\"; "
            + "create entity Mail { id: Int @primary; sent: Int?; made: Int; rules { unique(first_of(sent, made)) } }";

        const string rows = " (id, sent, made) VALUES (1, NULL, 7), (2, 7, 1)";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await postgres.ExecuteAsync(
            "CREATE FUNCTION public.\"coalesce\"(a integer, b integer) RETURNS integer LANGUAGE sql IMMUTABLE "
                + "AS 'SELECT COALESCE(a, b)'"
        );

        var applied = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(created));

        await Assert.That(applied.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(created);

        // Both rows have 7, so the index refuses them.
        await Assert
            .That(async () => await postgres.ExecuteAsync("INSERT INTO shop.mail" + rows))
            .Throws<PostgresException>();

        await Assert
            .That(async () => await sqlite.ExecuteAsync("INSERT INTO \"shop.mail\"" + rows))
            .Throws<SqliteException>();
    }

    // The code of the error, or null when the statement runs.
    private static async Task<string?> StateOfAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);

        try
        {
            await command.ExecuteNonQueryAsync();

            return null;
        }
        catch (PostgresException error)
        {
            return error.SqlState;
        }
    }
}
