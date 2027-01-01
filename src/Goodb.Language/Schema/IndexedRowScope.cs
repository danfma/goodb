using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What is around a computed member where an index is over it (106): the row, as a unit reads it, and nothing that would
/// compute a value once for it.
/// </summary>
internal sealed class IndexedRowScope(
    string member,
    UnitScope row,
    TargetDatabase database,
    List<DiagnosticInfo> diagnostics
) : PredicateScope(diagnostics)
{
    private readonly UnitScope _row = row;

    /// <summary>Whether a unit computes a part of the body once, in a place of its own, which no index is over.</summary>
    public bool HoldsAValue { get; private set; }

    public override bool IsOwnText => false;

    public override bool IsHeldBySchema => true;

    protected override string Subject => member;

    protected override TargetDatabase Database => database;

    public override Operand? Name(NameExpression name) => _row.Name(name);

    public override SqlExpr? KeptColumnOf(NameExpression row, string member) =>
        _row.KeptColumnOf(row, member);

    public override bool EndsInValueMember(NameExpression name) => _row.EndsInValueMember(name);

    public override bool IsKey(Expression expression) => _row.IsKey(expression);

    public override GoodbType? JsonTypeOf(Expression receiver) => _row.JsonTypeOf(receiver);

    public override Operand? Parameter(ParameterExpression parameter) => null;

    public override Operand? ListParameter(ParameterExpression parameter) => null;

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        new(new WrittenValueExpr(ConstantInput.Written(literal.Text, type), type), type)
        {
            IsLiteral = true,
        };

    public override Operand? ReadOnce(
        string name,
        System.Func<Operand?> read,
        System.Action<string> refuse,
        System.Func<Operand, bool>? isReadAgain = null
    ) =>
        base.ReadOnce(
            name,
            read,
            reason =>
            {
                HoldsAValue = true;
                refuse(reason);
            },
            isReadAgain
        );

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) => Report(ValueComparison.Unsupported(Subject, location, member?.Name, type, comparison));
}
