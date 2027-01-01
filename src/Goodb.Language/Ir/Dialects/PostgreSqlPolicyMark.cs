using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The condition of a policy as its comment has it (041). The comment is no SQL that runs: a program and a migration know
/// the policy by it, letter for letter, and refuse a table whose policy has another one. So it keeps the words of the first
/// version, a <c>COALESCE</c> inside another for a chain of <c>??</c> among them (#409).
/// </summary>
internal sealed class PostgreSqlPolicyMark : PostgreSqlCheckSql
{
    public static new readonly PostgreSqlPolicyMark Instance = new();

    public override IReadOnlyList<SqlExpr> ValuesOf(CoalesceExpr chain) =>
        [chain.Value, chain.Fallback];
}
