using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// What is around the body of a function while it is judged by itself (103): no unit, so nothing to read, and any value
/// may be computed once.
/// </summary>
internal sealed class JudgedBodyScope(
    string function,
    TargetDatabase database,
    List<DiagnosticInfo> diagnostics
) : PredicateScope(diagnostics)
{
    public override bool JudgesBody => true;

    protected override string Subject => function;

    protected override TargetDatabase Database => database;

    public override Operand? Name(NameExpression name) => null;

    public override Operand? Parameter(ParameterExpression parameter) => null;

    public override Operand? ListParameter(ParameterExpression parameter) => null;

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        new(new LiteralExpr(literal.Kind, literal.Text), type) { IsLiteral = true };

    public override string? ConstantText(Operand operand) =>
        operand.Sql is LiteralExpr literal ? literal.Text : null;

    public override Operand? ReadOnce(
        string name,
        System.Func<Operand?> read,
        System.Action<string> refuse,
        System.Func<Operand, bool>? isReadAgain = null
    ) => read();

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) => Report(ValueComparison.Unsupported(Subject, location, null, type, comparison));
}
