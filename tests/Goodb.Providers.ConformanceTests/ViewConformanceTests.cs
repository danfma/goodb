using System.Data.Common;
using System.Globalization;
using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The query of a <c>view</c> (099) as the databases keep it: nothing is bound, so each of its values is a literal of the
/// text, which has to mean what the parameter of a query would.
/// </summary>
public sealed class ViewConformanceTests
{
    private const string Schema = """
        module kept

        entity Row {
          id: Int @primary
          name: String
          mark: Char
          tiny: Byte
          small: Short
          big: Long
          ratio: Float
          precise: Double
          price: Decimal
          done: Bool
          code: Uuid
          at: DateTime
          wall: LocalDateTime
          day: Date
          time: Time
          note: String?
          tags: Set<String>
          facts: Map<String, Int>
        }
        """;

    private const string Columns =
        "id, name, mark, tiny, small, big, ratio, precise, price, done, code, at, wall, day, time, note, tags, facts";

    private const string PostgreSqlRow =
        """1, 'it''s', 'x', 7, -3, 9000000000, 1.5, -2.25, 10.50, true, '0f8fad5b-d9cb-469f-a165-70867728950e', '2026-01-02 03:04:05+00', '2026-01-02 03:04:05', '2026-01-02', '03:04:05', NULL, ARRAY['a'], '{"a": 1}'""";

    private const string SqliteRow =
        """1, 'it''s', 'x', 7, -3, 9000000000, 1.5, -2.25, '10.5', 1, '0F8FAD5B-D9CB-469F-A165-70867728950E', '2026-01-02 03:04:05.000000', '2026-01-02 03:04:05.000000', '2026-01-02', '03:04:05', NULL, '["a"]', '{"a":1}'""";

    [Test]
    [Arguments("r.id == 1")]
    [Arguments("r.id != 2")]
    [Arguments("r.name == \"it's\"")]
    [Arguments("r.name.StartsWith(\"it'\")")]
    [Arguments("r.name in [\"a\", \"it's\"]")]
    [Arguments("r.mark == \"x\"")]
    [Arguments("r.tiny == 7")]
    [Arguments("r.small == -3")]
    [Arguments("r.small - -3 == 0")]
    [Arguments("r.big == 9000000000")]
    [Arguments("r.ratio == 1.5")]
    [Arguments("r.precise == -2.25")]
    [Arguments("r.price == 10.5")]
    [Arguments("r.done == true")]
    [Arguments("r.code == \"0f8fad5b-d9cb-469f-a165-70867728950e\"")]
    [Arguments("r.at == \"2026-01-02T03:04:05Z\"")]
    [Arguments("r.at < std::now()")]
    [Arguments("r.wall == \"2026-01-02T03:04:05\"")]
    [Arguments("r.day == \"2026-01-02\"")]
    [Arguments("r.time == \"03:04:05\"")]
    [Arguments("(r.note ?? \"none\") == \"none\"")]
    [Arguments("r.tags.Contains(\"a\")")]
    [Arguments("r.facts[\"a\"] == 1")]
    public async Task A_literal_of_each_type_finds_its_row(string condition)
    {
        var found = await Rows($"from r in Row where {condition} select {{ r.id }}");
        var others = await Rows($"from r in Row where !({condition}) select {{ r.id }}");

        await Assert.That(found.Postgres).IsEquivalentTo(["1"]);
        await Assert.That(found.Sqlite).IsEquivalentTo(["1"]);
        await Assert.That(others.Postgres).IsEmpty();
        await Assert.That(others.Sqlite).IsEmpty();
    }

    [Test]
    [Arguments("from r in Row order by r.id take 5 select { r.id }", "1")]
    [Arguments("from r in Row order by r.id skip 1 take 5 select { r.id }", null)]
    [Arguments("from r in Row order by r.id pick 1 per r.name select { r.id }", "1")]
    [Arguments("from r in Row select { text = \"fixed\"; r.id }", "fixed|1")]
    [Arguments("from r in Row select { sum = r.id + 41 }", "42")]
    [Arguments(
        "from r in Row group r by r.name into g select { g.name; many = count(from r in g select r) }",
        "it's|1"
    )]
    [Arguments("from r in Row select { which = r.id == 1 ? \"one\" : \"more\" }", "one")]
    public async Task What_it_selects_is_what_its_query_would(string query, string? row)
    {
        var (postgres, sqlite) = await Rows(query);
        string[] expected = row is null ? [] : [row];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task<(IReadOnlyList<string> Postgres, IReadOnlyList<string> Sqlite)> Rows(
        string query
    )
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var postgres = new NpgsqlConnection(database.ConnectionString);
        await using var sqlite = new SqliteConnection("Data Source=:memory:");

        return (
            await RowsOf(postgres, PostgreSqlRenderer.Instance, query, PostgreSqlRow),
            await RowsOf(sqlite, SqliteRenderer.Instance, query, SqliteRow)
        );
    }

    private static async Task<IReadOnlyList<string>> RowsOf(
        DbConnection connection,
        ISqlDialectRenderer renderer,
        string query,
        string row
    )
    {
        var project = ProjectCheck.Run(
            [new ProjectFile("kept.goql", $"{Schema}\n\nview Kept {{ {query} }}")],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        );

        if (project.Diagnostics.Count > 0)
        {
            throw new InvalidOperationException(
                string.Join("\n", project.Diagnostics.Select(x => x.Message))
            );
        }

        var view = project.Entities.Views.Views.Single();
        var tables = DatabaseLowering.Lower(
            [.. project.Files.Select(x => x.Schema)],
            NamingConvention.SnakeCase
        );

        var table = renderer.QualifyTable(tables.Tables.Single().Table);

        await connection.OpenAsync();

        // A view calls the functions of the provider where a query does, and a session gives them to its connection.
        await using var session = connection is SqliteConnection sqlite
            ? GoodbSqlite.CreateSession(sqlite)
            : null;

        foreach (
            var sql in RepositorySchemas
                .Statements(tables, renderer)
                .Append($"INSERT INTO {table} ({Columns}) VALUES ({row})")
                .Append(
                    renderer.CreateView(
                        view.Name,
                        view.Columns,
                        view.Statement,
                        view.Binds,
                        isMaterialized: false
                    )
                )
        )
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        await using var read = connection.CreateCommand();

        read.CommandText =
            $"SELECT {string.Join(", ", view.Columns.Select(renderer.Quote))} FROM {renderer.QualifyTable(view.Name)}";

        await using var reader = await read.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    "|",
                    Enumerable
                        .Range(0, reader.FieldCount)
                        .Select(x =>
                            Convert.ToString(reader.GetValue(x), CultureInfo.InvariantCulture)
                        )
                )
            );
        }

        return rows;
    }
}
