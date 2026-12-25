using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// What a check holds, and the text each database gets of it, which is that of the schemas already in databases.
public sealed class CheckConditionTests
{
    [Test]
    [Arguments("@min(0) a: Int", "BoundCondition", "\"a\" >= 0", "\"a\" >= 0")]
    [Arguments(
        "@range(-5, 5) a: Int",
        "BoundCondition",
        "\"a\" >= -5 AND \"a\" <= 5",
        "\"a\" >= -5 AND \"a\" <= 5"
    )]
    [Arguments(
        "@max(1.00000000000000000001) a: Long",
        "BoundCondition",
        "CAST(\"a\" AS numeric) <= '1.00000000000000000001'",
        "CAST(\"a\" AS TEXT) COLLATE goodb_decimal <= '1.00000000000000000001'"
    )]
    [Arguments(
        """@max("9999-12-31T23:59:59.999999Z") a: DateTime""",
        "BoundCondition",
        "\"a\" <= TIMESTAMP WITH TIME ZONE 'infinity'",
        "\"a\" <= '9999-12-31 23:59:59.999999'"
    )]
    [Arguments(
        """@min("12:00:00.000001") a: Time""",
        "BoundCondition",
        "\"a\" >= TIME '12:00:00.000001'",
        "\"a\" >= '12:00:00.0000010'"
    )]
    [Arguments(
        """@one_of("x", "DATE '2024-01-01'") a: String""",
        "OneOfCondition",
        "\"a\" IN ('x', 'DATE ''2024-01-01''')",
        "\"a\" IN ('x', 'DATE ''2024-01-01''')"
    )]
    [Arguments(
        """@one_of("2024-01-31") a: Date""",
        "OneOfCondition",
        "\"a\" IN (DATE '2024-01-31')",
        "\"a\" IN ('2024-01-31')"
    )]
    [Arguments(
        "@max_length(3) a: String",
        "LengthCondition",
        "length(\"a\") <= 3",
        "length(\"a\") <= 3"
    )]
    [Arguments("""@regex("^a'$") a: String""", "PatternCondition", "\"a\" ~ '^a''$'", "")]
    public async Task Of_an_annotation(
        string member,
        string condition,
        string postgres,
        string sqlite
    )
    {
        var constraint = LoweredSchemas
            .TableOf($"module app; entity E {{ @primary id: Int; {member}; }}")
            .TableConstraints!.Single();

        await Assert.That(constraint.Condition!.GetType().Name).IsEqualTo(condition);

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .IsEqualTo(postgres);

        await Assert.That(SqliteRenderer.Instance.CheckCondition(constraint)).IsEqualTo(sqlite);
    }

    // The text of a comparison for SQLite depends on the whole check: the same 'n == x' is written otherwise beside a
    // conversion of something computed.
    [Test]
    [Arguments(
        "n == x",
        "CAST(\"n\" AS double precision) = \"x\"",
        "CAST(\"n\" AS double precision) = \"x\""
    )]
    [Arguments(
        "a + b == d && n == x",
        "CAST(\"a\" + \"b\" AS numeric) = \"d\" AND CAST(\"n\" AS double precision) = \"x\"",
        "CAST(\"a\" + \"b\" AS TEXT) COLLATE goodb_decimal = \"d\" AND CAST(\"n\" AS REAL) = \"x\""
    )]
    [Arguments("(n) == f", "( CAST(\"n\" AS real) ) = \"f\"", "( goodb_single(\"n\") ) = \"f\"")]
    [Arguments(
        "n == d",
        "CAST(\"n\" AS numeric) = \"d\"",
        "CAST(\"n\" AS TEXT) COLLATE goodb_decimal = \"d\""
    )]
    public async Task Of_an_expression(string expression, string postgres, string sqlite)
    {
        var constraint = LoweredSchemas
            .TableOf(
                $"module app; @check({expression}) entity E {{ @primary id: Int; a: Int; b: Int; n: Long; x: Double; f: Float; d: Decimal; }}"
            )
            .TableConstraints!.Single();

        await Assert.That(constraint.Condition).IsTypeOf<ExpressionCondition>();

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .IsEqualTo(postgres);

        await Assert.That(SqliteRenderer.Instance.CheckCondition(constraint)).IsEqualTo(sqlite);
    }
}
