using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece C: each form of check, kept by the lowering as what it holds and written by each dialect, takes and refuses
/// on the real databases the rows that it did when it was text.
/// </summary>
public sealed class CheckFormConformanceTests
{
    private static readonly bool[] TakenThenRefused = [true, false];

    // A member of each form, then a row it takes and one it refuses, both as the values of its columns in SQL.
    [Test]
    [Arguments("a: Int @min(2)", "2", "1")]
    [Arguments("a: Int @range(-5, 5)", "-5", "6")]
    [Arguments("a: Long @max(1.00000000000000000001)", "1", "2")]
    [Arguments("a: String @one_of(\"x\", \"it's\")", "'it''s'", "'y'")]
    [Arguments("a: String @max_length(3)", "'abc'", "'abcd'")]
    [Arguments("a: String @min_length(2)", "'ab'", "'a'")]
    [Arguments("a: Date @min(\"2024-01-01\")", "'2024-01-01'", "'2023-12-31'")]
    [Arguments("a: Date @one_of(\"2024-01-31\")", "'2024-01-31'", "'2024-02-01'")]
    [Arguments("a: Time @max(\"12:00\")", "'11:59:59'", "'13:00:00'")]
    [Arguments(
        "a: DateTime @max(\"2030-01-01T00:00:00Z\")",
        "'2029-01-01 00:00:00'",
        "'2031-01-01 00:00:00'"
    )]
    public async Task Of_an_annotation(string member, string taken, string refused) =>
        await Holds($"{member};", "a", taken, refused);

    [Test]
    // Computed or parenthesised wholes, compared as what the other side is.
    [Arguments("a + b == d", "a: Int; b: Int; d: Decimal", "1, 2, '3'", "1, 2, '3.5'")]
    [Arguments("(a) == f", "a: Int; f: Float", "16777217, 16777216", "16777210, 16777216")]
    [Arguments("a + 0 == f", "a: Int; f: Float", "16777217, 16777216", "16777210, 16777216")]
    [Arguments(
        "(n) == x",
        "n: Long; x: Double",
        "9007199254740993, 9007199254740992",
        "9007199254740000, 9007199254740992"
    )]
    // Beside a conversion of something computed, the conversion of a column is written otherwise for SQLite.
    [Arguments(
        "a + b == d && n == x",
        "a: Int; b: Int; d: Decimal; n: Long; x: Double",
        "1, 2, '3', 9007199254740993, 9007199254740992",
        "1, 2, '3', 9007199254740000, 9007199254740992"
    )]
    [Arguments("n == x", "n: Long; x: Double", "4, 4", "4, 5")]
    // More digits than a double holds.
    [Arguments(
        "d in [1, 99999999999999999999.0]",
        "d: Decimal",
        "'99999999999999999999'",
        "'99999999999999999998'"
    )]
    [Arguments("d > 0.1234567890123456789", "d: Decimal", "'0.123456789012345679'", "'0.1'")]
    [Arguments("d >= \"2024-01-01\"", "d: Date", "'2024-01-01'", "'2023-12-31'")]
    [Arguments("t == \"12:00\"", "t: Time", "'12:00:00'", "'12:00:01'")]
    public async Task Of_a_condition(string condition, string members, string taken, string refused)
    {
        var declared = members.Split("; ");

        await Holds(
            $"marker: Int? @check({condition}); {string.Join(' ', declared.Select(x => x + ";"))}",
            string.Join(", ", declared.Select(x => x.Split(':')[0])),
            taken,
            refused
        );
    }

    // SQLite has no expression for a pattern, and the build gives it none.
    [Test]
    public async Task Of_a_pattern()
    {
        var database = Lower("a: String @regex(\"^a'+$\");");

        await using var server = await PostgresDatabase.CreateAsync();
        var postgres = await OnPostgreSql(server, database, "a", "'a'''", "'b'");

        await Assert.That(postgres).IsEquivalentTo(TakenThenRefused);
    }

    private static async Task Holds(string members, string columns, string taken, string refused)
    {
        var database = Lower(members);

        await using var server = await PostgresDatabase.CreateAsync();
        var postgres = await OnPostgreSql(server, database, columns, taken, refused);
        var sqlite = await OnSqlite(database, columns, taken, refused);

        await Assert.That(postgres).IsEquivalentTo(TakenThenRefused);
        await Assert.That(sqlite).IsEquivalentTo(TakenThenRefused);
    }

    private static DatabaseTables Lower(string members)
    {
        var schema = SchemaReader.Read(
            "checks.goql",
            $"module checks; entity Held {{ id: Int @primary; {members} }}",
            NamingConvention.SnakeCase
        )!;

        return schema.IsValid
            ? DatabaseLowering.Lower([schema], NamingConvention.SnakeCase)
            : throw new InvalidOperationException(string.Join('\n', schema.Diagnostics));
    }

    private static IEnumerable<string> Inserts(string columns, params string[] rows) =>
        rows.Select(
            (row, at) => $"INSERT INTO checks.held (id, {columns}) VALUES ({at + 1}, {row})"
        );

    // Whether each row is taken.
    private static async Task<List<bool>> OnPostgreSql(
        PostgresDatabase server,
        DatabaseTables database,
        string columns,
        params string[] rows
    )
    {
        await using var connection = new NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync();

        async Task Run(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        foreach (var sql in RepositorySchemas.Statements(database, PostgreSqlRenderer.Instance))
        {
            await Run(sql);
        }

        var taken = new List<bool>();

        foreach (var sql in Inserts(columns, rows))
        {
            try
            {
                await Run(sql);
                taken.Add(true);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.CheckViolation)
            {
                taken.Add(false);
            }
        }

        return taken;
    }

    private static async Task<List<bool>> OnSqlite(
        DatabaseTables database,
        string columns,
        params string[] rows
    )
    {
        await using var source = GoodbSqlite.CreateDataSource(
            $"Data Source=checks_{Guid.NewGuid():N};Mode=Memory;Cache=Shared"
        );

        await using var session = await source.OpenAsync();

        foreach (var sql in RepositorySchemas.Statements(database, SqliteRenderer.Instance))
        {
            await session.ExecuteAsync(new AdmittedStatement(new PreparedStatement(sql)));
        }

        var taken = new List<bool>();

        // SQLite has no schemas: the module is in the name of the table.
        var table = SqliteRenderer.Instance.QualifyTable(database.Tables[0].Table);

        foreach (var sql in Inserts(columns, rows))
        {
            try
            {
                await session.ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement(sql.Replace("checks.held", table)))
                );

                taken.Add(true);
            }
            catch (DbException e)
                when (e.Message.Contains("CHECK constraint", StringComparison.Ordinal))
            {
                taken.Add(false);
            }
        }

        return taken;
    }
}
