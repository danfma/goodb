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
    [Arguments("a: Int @min(0)", "BoundCondition", "\"a\" >= 0", "\"a\" >= 0")]
    [Arguments(
        "a: Int @range(-5, 5)",
        "BoundCondition",
        "\"a\" >= -5 AND \"a\" <= 5",
        "\"a\" >= -5 AND \"a\" <= 5"
    )]
    [Arguments(
        "a: Long @max(1.00000000000000000001)",
        "BoundCondition",
        "CAST(\"a\" AS numeric) <= '1.00000000000000000001'",
        "CAST(\"a\" AS TEXT) COLLATE goodb_decimal <= '1.00000000000000000001'"
    )]
    [Arguments(
        """a: DateTime @max("9999-12-31T23:59:59.999999Z")""",
        "BoundCondition",
        "\"a\" <= TIMESTAMP WITH TIME ZONE 'infinity'",
        "\"a\" <= '9999-12-31 23:59:59.999999'"
    )]
    [Arguments(
        """a: Time @min("12:00:00.000001")""",
        "BoundCondition",
        "\"a\" >= TIME '12:00:00.000001'",
        "\"a\" >= '12:00:00.0000010'"
    )]
    [Arguments(
        """a: String @one_of("x", "DATE '2024-01-01'")""",
        "OneOfCondition",
        "\"a\" IN ('x', 'DATE ''2024-01-01''')",
        "\"a\" IN ('x', 'DATE ''2024-01-01''')"
    )]
    [Arguments(
        """a: Date @one_of("2024-01-31")""",
        "OneOfCondition",
        "\"a\" IN (DATE '2024-01-31')",
        "\"a\" IN ('2024-01-31')"
    )]
    [Arguments(
        "a: String @max_length(3)",
        "LengthCondition",
        "length(\"a\") <= 3",
        "length(\"a\") <= 3"
    )]
    [Arguments("""a: String @regex("^a'$")""", "PatternCondition", "\"a\" ~ '^a''$'", "")]
    public async Task Of_an_annotation(
        string member,
        string condition,
        string postgres,
        string sqlite
    )
    {
        var constraint = LoweredSchemas
            .TableOf($"module app; entity E {{ id: Int @primary; {member}; }}")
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
                $"module app; entity E {{ id: Int @primary; a: Int; b: Int; n: Long; x: Double; f: Float; d: Decimal; rules {{ check({expression}); }} }}"
            )
            .TableConstraints!.Single();

        await Assert.That(constraint.Condition).IsTypeOf<ExpressionCondition>();

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .IsEqualTo(postgres);

        await Assert.That(SqliteRenderer.Instance.CheckCondition(constraint)).IsEqualTo(sqlite);
    }
}
