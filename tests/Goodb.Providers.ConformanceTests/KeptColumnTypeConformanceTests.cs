using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The types that <c>@postgres::column_type</c> may give what a kept column (116) is made of, held against those that
/// PostgreSQL makes one of.
/// </summary>
public sealed class KeptColumnTypeConformanceTests
{
    private static readonly string[] Types =
    [
        "Uuid",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Decimal",
        "Float",
        "Double",
        "Bool",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
        "Json",
        "JsonText",
        "Bytes",
    ];

    private static readonly string[] Columns =
    [
        "uuid",
        "text",
        "varchar(36)",
        "char(36)",
        "smallint",
        "integer",
        "bigint",
        "numeric(9,2)",
        "real",
        "float8",
        "boolean",
        "timestamptz",
        "timestamp",
        "date",
        "time",
        "timetz",
        "jsonb",
        "json",
        "bytea",
    ];

    // PostgreSQL makes them, by the time zone of the session that writes the row.
    private static readonly string[] ByTimeZone =
    [
        "DateTime of timestamp",
        "DateTime of date",
        "LocalDateTime of timestamptz",
        "Date of timestamptz",
        "Time of timestamptz",
    ];

    [Test]
    public async Task What_the_build_takes_is_what_the_database_makes()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var refusedAlone = new List<string>();
        var takenAlone = new List<string>();

        foreach (var type in Types)
        {
            foreach (var column in Columns)
            {
                var isTaken = ColumnTypeTable.IsConvertedToItsOwn(
                    DatabaseColumnType.From(column)!.Value,
                    type
                );

                var isMade = await IsMadeAsync(database, type, column);

                if (isTaken != isMade)
                {
                    (isTaken ? takenAlone : refusedAlone).Add($"{type} of {column}");
                }
            }
        }

        await Assert.That(takenAlone).IsEmpty();
        await Assert.That(refusedAlone).IsEquivalentTo(ByTimeZone);
    }

    private static async Task<bool> IsMadeAsync(
        AppliedDatabase database,
        string type,
        string column
    )
    {
        var kept = PostgreSqlRenderer.Instance.TypeName(type);

        try
        {
            await database.ExecuteAsync(
                $"CREATE TABLE made (a {column}, b {kept} GENERATED ALWAYS AS (a) STORED); DROP TABLE made"
            );

            return true;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DatatypeMismatch)
        {
            return false;
        }
    }
}
