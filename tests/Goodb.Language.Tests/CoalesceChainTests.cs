using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Language.Tests;

/// <summary>#409: a chain of <c>??</c> is one <c>COALESCE</c>, save where a value would become another one.</summary>
public sealed class CoalesceChainTests
{
    private const string Members =
        "id: Int @primary; a: Int?; b: Int?; n: Long?; x: Double?; f: Float?; d: Decimal?; s: String?; t: String?; "
        + "u: Uuid?; c: String? @postgres::column_type(\"citext\"); w: Uuid? @postgres::column_type(\"text\")";

    [Test]
    [Arguments("this.a ?? this.b ?? this.id", "COALESCE(\"a\", \"b\", \"id\")")]
    [Arguments("(this.a ?? this.b) ?? this.id", "COALESCE(\"a\", \"b\", \"id\")")]
    [Arguments("this.a ?? (this.b ?? this.a) ?? 1", "COALESCE(\"a\", \"b\", \"a\", 1)")]
    [Arguments(
        "this.n ?? this.a ?? 0",
        "COALESCE(\"n\", CAST(\"a\" AS bigint), CAST(0 AS bigint))"
    )]
    [Arguments(
        "this.x ?? this.f ?? this.f",
        "COALESCE(\"x\", (CAST((COALESCE(\"f\", \"f\")) AS double precision)))"
    )]
    [Arguments(
        "this.w ?? (this.u ?? this.u)",
        "COALESCE(\"w\", CAST((COALESCE(\"u\", \"u\")) AS text))"
    )]
    public async Task In_an_index_on_postgresql(string body, string sql)
    {
        var table = LoweredSchemas.TableOf(
            $"module app; entity E {{ {Members}; rules {{ index(m) }} }}; extension E {{ m {{ {body} }} }}"
        );

        await Assert.That(table.Indexes).IsNotEmpty();

        var key = PostgreSqlRenderer.Instance.IndexKey(table.Indexes!.Single().Columns.Single());

        await Assert.That(key).IsEqualTo(sql);
    }

    [Test]
    [Arguments("(a ?? b ?? 0) > 0", "( COALESCE( \"a\" , \"b\" , 0 ) ) > 0")]
    [Arguments("((a ?? b) ?? 0) > 0", "( COALESCE( \"a\" , \"b\" , 0 ) ) > 0")]
    [Arguments("(s ?? t ?? \"x\") != \"y\"", "( COALESCE( \"s\" , \"t\" , 'x' ) ) <> 'y'")]
    public async Task In_a_check_on_both_databases(string expression, string sql)
    {
        var constraint = LoweredSchemas
            .TableOf($"module app; entity E {{ {Members}; rules {{ check({expression}) }} }}")
            .TableConstraints!.Single();

        await Assert.That(PostgreSqlRenderer.Instance.CheckCondition(constraint)).IsEqualTo(sql);
        await Assert.That(SqliteRenderer.Instance.CheckCondition(constraint)).IsEqualTo(sql);
    }
}
