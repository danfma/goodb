using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// The names of the body of a function that is written in GoodbQL (103): its parameters, which stand for what a call
/// gives, and its <c>let</c>s. What the body binds or computes once is that of the scope of the call.
/// </summary>
/// <param name="caller">The scope of the call, which another body may be.</param>
/// <param name="site">Where the body is written.</param>
/// <param name="function">The function.</param>
/// <param name="arguments">What each parameter stands for, by its name; none for one that is not read.</param>
/// <param name="diagnostics">What is wrong with the body.</param>
internal sealed class FunctionBodyScope(
    PredicateScope caller,
    CallSite site,
    WrittenFunction function,
    IReadOnlyDictionary<string, Operand> arguments,
    List<DiagnosticInfo> diagnostics
) : PredicateScope(diagnostics)
{
    // What a statement is written with, and the nesting that a compiler can follow.
    private const int MostParts = 4096;
    private const int MostLevels = 512;

    private readonly Dictionary<string, Operand> _lets = new();

    protected override string Subject => function.Name;

    protected override TargetDatabase Database => site.Functions.Database;

    public override string? JsonReadRefusal => caller.JsonReadRefusal;

    /// <summary>
    /// The value of the body, or null after reporting why it has none.
    /// </summary>
    /// <param name="reads">How often each <c>let</c> is read; one that nothing reads is not computed.</param>
    /// <param name="expected">The type of the result, where it is known.</param>
    public Operand? Read(FunctionReadCount reads, GoodbType? expected)
    {
        var translator = new PredicateTranslator(this);

        foreach (var let in function.Lets)
        {
            if (reads(let.Name) is var count && count == 0)
            {
                continue;
            }

            var value =
                count == 1
                    ? ReadLet(let, translator)
                    : ReadOnce(
                        let.Name,
                        () => ReadLet(let, translator),
                        reason => RefuseHeld(let.Name, reason, let.Value.Location)
                    );

            if (value is null || IsTooLarge(value, let.Value.Location))
            {
                return null;
            }

            _lets[let.Name] = Named(value, value.Type, value.Absence);
        }

        var result = expected is { } type
            ? translator.Value(function.Result!, type)
            : translator.Read(function.Result!);

        return result is null || IsTooLarge(result, function.Result!.Location) ? null : result;
    }

    /// <summary>The value of a <c>let</c> that was read, or null.</summary>
    public Operand? LetNamed(string name) => _lets.TryGetValue(name, out var value) ? value : null;

    /// <summary>
    /// What a name stands for: the value alone, with nothing of the member or the parameter that it came from, so that a
    /// body means the same at each of its calls. What is around the name leaves it whole.
    /// </summary>
    public static Operand Named(Operand value, GoodbType type, Absence absence) =>
        new(IsWhole(value.Sql) ? value.Sql : new GroupExpr(value.Sql), type) { Absence = absence };

    // What no operator beside it can take a part of.
    private static bool IsWhole(SqlExpr sql) =>
        sql
            is ColumnExpr
                or ParamExpr
                or RowValueExpr
                or GroupExpr
                or CaseExpr
                or CoalesceExpr
                or DatabaseCallExpr
                or ScalarExpr
                or SessionExpr
                or NowExpr
                or NullExpr;

    private static Operand? ReadLet(FunctionLet let, PredicateTranslator translator) =>
        translator.Read(let.Value);

    private bool IsTooLarge(Operand value, LocationInfo location)
    {
        if (!SqlInspect.Exceeds(value.Sql, MostParts, MostLevels))
        {
            return false;
        }

        Report(
            DiagnosticDescriptors.FunctionCallTooLarge,
            location,
            function.Name,
            $"with what it calls, it has more than {MostParts} parts, or more than {MostLevels} inside one another; read a value fewer times, or call fewer functions"
        );

        return true;
    }

    private void RefuseHeld(string name, string reason, LocationInfo location) =>
        Report(
            DiagnosticDescriptors.ArgumentNotHeld,
            location,
            FunctionCallTranslator.NotHeld(function.Name, name, reason)
        );

    public override Operand? ReadOnce(
        string name,
        System.Func<Operand?> read,
        System.Action<string> refuse
    ) => IsSkippable ? base.ReadOnce(name, read, refuse) : caller.ReadOnce(name, read, refuse);

    // 'RefusesMissing' and 'BoundAsText' are of a unit alone: a parameter with '?' is read here as a member that may have
    // no value is, whatever the call gives, and the text of a document is compared with none.

    // What a body gives to one that does not read it was judged with the body.
    public override bool AcceptsUnread(System.Func<Operand?> read) =>
        !caller.JudgesBody || base.AcceptsUnread(read);

    public override Operand? Parameter(ParameterExpression parameter) =>
        arguments.TryGetValue(parameter.Name, out var value) ? value : null;

    public override bool MayBeMissing(ParameterExpression parameter) =>
        function.Parameters.Any(x => x.Name == parameter.Name && x.TakesNull);

    public override Operand? ListParameter(ParameterExpression parameter)
    {
        Invalid(
            parameter.Location,
            $"'{parameter.Name}' is one value; 'in' takes the values themselves here, as in 'x in (1, 2)'"
        );

        return null;
    }

    public override Operand? Name(NameExpression name)
    {
        var first = name.Segments[0];

        if (name.Segments.Count == 1 && LetNamed(first.Text) is { } value)
        {
            return value;
        }

        Invalid(
            first.Location,
            $"'{first.Text}' is neither a parameter nor a 'let' before it of function '{function.Name}'"
        );

        return null;
    }

    public override bool EndsInValueMember(NameExpression name) =>
        name.Segments.Count > 1 && LetNamed(name.Segments[0].Text) is not null;

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        caller.Literal(literal, type);

    public override string? ConstantText(Operand operand) => caller.ConstantText(operand);

    public override bool TryJudgeZoneBeforeSend(Operand zone) =>
        caller.TryJudgeZoneBeforeSend(zone);

    public override bool TakesFallbackOf(GoodbType type) => caller.TakesFallbackOf(type);

    public override GoodbType? JsonTypeOf(Expression receiver)
    {
        var type = receiver.Unwrapped switch
        {
            ParameterExpression parameter => Parameter(parameter)?.Type,
            NameExpression { Segments.Count: 1 } name => LetNamed(name.Segments[0].Text)?.Type,
            FunctionExpression call => site.ResultTypeOf(call),
            CoalesceExpression coalesce => JsonTypeOf(coalesce.Left) ?? JsonTypeOf(coalesce.Right),
            ChoiceExpression choice => JsonTypeOf(choice.Then) ?? JsonTypeOf(choice.Otherwise),
            _ => null,
        };

        return type is { IsJson: true } ? type : null;
    }

    public override Operand? DatabaseCall(
        FunctionExpression call,
        PredicateTranslator translator
    ) => new FunctionCallTranslator(this, translator, site).Translate(call);

    public override Operand? Session(SessionExpression value) =>
        OnlyComputes(
            value,
            $"Function '{function.Name}' reads '{SessionExpression.Prefix}{value.Name}'"
        );

    public override Operand? Aggregate(AggregateCallExpression call) =>
        OnlyComputes(
            call,
            $"Function '{function.Name}' calls '{call.Name}', which aggregates rows"
        );

    public override Operand? Subquery(SubqueryExpression subquery) =>
        OnlyComputes(subquery, $"Function '{function.Name}' reads a query");

    private Operand? OnlyComputes(Expression expression, string problem)
    {
        Report(DiagnosticDescriptors.FunctionBodyOnlyComputes, expression.Location, problem);

        return null;
    }

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) => Report(ValueComparison.Unsupported(Subject, location, member?.Name, type, comparison));
}

/// <summary>How often a name of a body is read to compute its result.</summary>
internal delegate int FunctionReadCount(string name);
