using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Writes what is computed of one row as an expression of the language over the members of its entity (106): what a
/// migration holds of a computed member, whose body may be another one by the time it is replayed.
/// </summary>
/// <param name="members">What an index of the entity may name.</param>
/// <param name="convention">How the project names its columns.</param>
/// <param name="moduleOf">How a call names the module of a function, or null where it needs none.</param>
/// <param name="location">Where the computed member is named, which is where all of it stands.</param>
internal sealed class RowExpression(
    IReadOnlyList<PropertyModel> members,
    NamingConvention convention,
    Func<DatabaseFunction, string?> moduleOf,
    LocationInfo location
)
{
    /// <summary>The expression, or null where the language has no form for a part of it.</summary>
    public Expression? Of(SqlExpr sql) =>
        sql switch
        {
            GroupExpr x => Of(x.Inner) is { } inner ? Grouped(inner) : null,
            ColumnExpr or GuardedExpr => MemberOf(sql),
            WrittenValueExpr x => LiteralOf(x.Input),
            NullExpr => new NullExpression(location),
            ComparedWholeExpr x => Of(x.Operand),
            CastExpr x => Of(x.Operand) is { } value ? Cast(value, x.To) : null,
            LogicalExpr x => Pair(
                x.Left,
                x.Right,
                (left, right) => new LogicalExpression(x.Operator, left, right, location)
            ),
            ComparisonExpr x => Pair(
                x.Left,
                x.Right,
                (left, right) => new ComparisonExpression(left, x.Operator, right, location)
            ),
            ArithmeticExpr { Unit: { } unit } x => Moved(x, unit),
            ArithmeticExpr x => Pair(
                x.Left,
                x.Right,
                (left, right) => new ArithmeticExpression(left, x.Operator, right, location)
            ),
            ConcatExpr x => Pair(
                x.Left,
                x.Right,
                (left, right) =>
                    new ArithmeticExpression(left, ArithmeticOperator.Add, right, location)
            ),
            CoalesceExpr x => Pair(
                x.Value,
                x.Fallback,
                (left, right) => new CoalesceExpression(left, right, location)
            ),
            NotExpr x => Around(x.Operand, operand => new NotExpression(operand, location)),
            NegateExpr x => Around(x.Operand, operand => new NegationExpression(operand, location)),
            IsNullExpr x => Around(
                x.Operand,
                operand => new NullTestExpression(operand, x.Negated, location)
            ),
            LikeExpr x => Around(
                x.Text,
                operand => new LikeExpression(operand, Text(PatternOf(x.Pattern)), location)
            ),
            CaseExpr x => Choice(x),
            InExpr x => Membership(x),
            TextFunctionExpr x => FunctionOf(x),
            MomentPartExpr x => MomentOf(x),
            DatabaseCallExpr x => Call(moduleOf(x.Function), x.Function.Name, [.. x.Arguments]),
            _ => null,
        };

    private NameExpression? MemberOf(SqlExpr read)
    {
        var member = members.FirstOrDefault(x =>
            !EntityColumns.IsSeveralColumns(x) && MemberColumn.Of(x, convention).Equals(read)
        );

        return member is null ? null : Name(member.Name.Split('.'));
    }

    private NameExpression Name(IEnumerable<string> path) =>
        new(
            new EquatableArray<NameSegment>([.. path.Select(x => new NameSegment(x, location))]),
            location
        );

    private LiteralExpression? LiteralOf(ConstantInput constant) =>
        constant switch
        {
            NumberConstant x => new LiteralExpression(LiteralKind.Number, x.Text, location),
            BooleanConstant x => new LiteralExpression(
                LiteralKind.Boolean,
                x.Value ? "true" : "false",
                location
            ),
            TextConstant x => Text(x.Text),
            CharConstant x => Text(x.Value.ToString()),
            UuidConstant x => Text(x.Value.ToString("D")),
            InstantConstant x => Text(Moment(x.Ticks, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF") + "Z"),
            LocalDateTimeConstant x => Text(Moment(x.Ticks, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF")),
            DateConstant x => Text(Moment(x.Value.Ticks, "yyyy-MM-dd")),
            TimeConstant x => Text(Moment(x.Ticks, "HH:mm:ss.FFFFFFF")),
            _ => null,
        };

    private static string Moment(long ticks, string format) =>
        new DateTime(ticks).ToString(format, CultureInfo.InvariantCulture);

    private LiteralExpression Text(string text) => new(LiteralKind.Text, text, location);

    private static string PatternOf(LikePattern pattern) =>
        string.Concat(
            pattern.Pieces.Select(x =>
                x.Kind switch
                {
                    LikePieceKind.AnyRun => "%",
                    LikePieceKind.AnyCharacter => "_",
                    _ when x.Character is '%' or '_' or '\\' => "\\" + x.Character,
                    _ => x.Character.ToString(),
                }
            )
        );

    private GroupedExpression Cast(Expression value, GoodbType type) =>
        new(
            new JsonValueExpression(
                AsOperand(value),
                new EquatableArray<Expression>([]),
                type.Name,
                location,
                location
            )
            {
                Target = new CastTarget(type, Scalar: null, CSharp: null),
            },
            location
        );

    private Expression? Pair(
        SqlExpr left,
        SqlExpr right,
        Func<Expression, Expression, Expression> write
    ) =>
        Of(left) is { } first && Of(right) is { } second
            ? write(AsOperand(first), AsOperand(second))
            : null;

    private Expression? Around(SqlExpr operand, Func<Expression, Expression> write) =>
        Of(operand) is { } value ? write(AsOperand(value)) : null;

    // SQL writes these two as functions, which need no parentheses there.
    private Expression AsOperand(Expression value) =>
        value is ChoiceExpression or CoalesceExpression ? Grouped(value) : value;

    private Expression Grouped(Expression value) =>
        value is GroupedExpression ? value : new GroupedExpression(value, location);

    private ChoiceExpression? Choice(CaseExpr choice) =>
        Of(choice.Condition) is { } condition
        && Of(choice.Then) is { } then
        && Of(choice.Otherwise) is { } otherwise
            ? new ChoiceExpression(
                AsOperand(condition),
                AsOperand(then),
                AsOperand(otherwise),
                location
            )
            : null;

    private Expression? Membership(InExpr membership)
    {
        var items = membership
            .Items.Select(x => x is WrittenValueExpr value ? LiteralOf(value.Input) : null)
            .OfType<LiteralExpression>()
            .ToList();

        return items.Count < membership.Items.Count
            ? null
            : Around(
                membership.Operand,
                operand => new MembershipExpression(
                    operand,
                    Parameter: null,
                    new EquatableArray<LiteralExpression>([.. items]),
                    membership.Negated,
                    location
                )
            );
    }

    private FunctionExpression? FunctionOf(TextFunctionExpr function)
    {
        var text =
            function.Function == TextFunction.ByteLength ? TextFunction.Length : function.Function;

        var name = LanguageFunctions.All.First(x => x.Text == text).Name;

        return Call(
            LanguageFunctions.Library,
            name,
            function.Argument is { } sought ? [function.Text, sought] : [function.Text]
        );
    }

    private ArithmeticExpression? Moved(ArithmeticExpr moved, DurationUnit unit)
    {
        var name = LanguageFunctions.All.First(x => x.Duration == unit).Name;
        var instant = Of(moved.Left);
        var duration = Call(LanguageFunctions.Library, name, [moved.Right]);

        return instant is null || duration is null
            ? null
            : new ArithmeticExpression(AsOperand(instant), moved.Operator, duration, location);
    }

    private FunctionExpression? Call(string? library, string name, IReadOnlyList<SqlExpr> values)
    {
        var arguments = values.Select(Of).OfType<Expression>().ToList();

        return arguments.Count < values.Count
            ? null
            : new FunctionExpression(
                library,
                name,
                new EquatableArray<Expression>([.. arguments]),
                location
            );
    }

    // After a member it is one more name of its path, as the parser reads it.
    private Expression? MomentOf(MomentPartExpr moment)
    {
        var part = MethodCatalog.NameOf(moment.Part);

        return Of(moment.Moment) switch
        {
            null => null,
            NameExpression x => Name([.. x.Segments.Select(y => y.Text), part]),
            PropertyExpression x => new PropertyExpression(x, part, location),
            { } x => new PropertyExpression(Grouped(x), part, location),
        };
    }
}
