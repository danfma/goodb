using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What the names, the literals and the calls of the expression of an index mean (106): a name alone is a member of the
/// entity, and a literal is part of the text.
/// </summary>
/// <param name="entity">The entity of the index.</param>
/// <param name="members">What an index of it may name.</param>
/// <param name="functions">The functions that its module may call.</param>
/// <param name="convention">How the project names its columns.</param>
/// <param name="diagnostics">What is wrong with the expression.</param>
internal sealed class IndexExpressionScope(
    string entity,
    IReadOnlyList<PropertyModel> members,
    DeclaredFunctions functions,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics
) : PredicateScope(diagnostics)
{
    public override bool IsOfAnIndexKey => true;

    protected override string Subject => entity;

    // Which function a name of the language is was told when what has it was read (LanguageCalls), and the module may declare
    // one of that name in a later migration, which changes nothing that an earlier one made.
    public override bool DeclaresFunction(string name) =>
        LanguageFunctions.Find(name) is null && functions.Find(functions.Module, name) is not null;

    // What the databases of the project make of the SQL is asked of it once it is written.
    protected override TargetDatabase Database => TargetDatabase.Every;

    public override Operand? Name(NameExpression name)
    {
        if (MemberAt(name, name.Segments.Count) is not { } member)
        {
            Report(DiagnosticDescriptors.ConstraintUnknownMember, name.Location, name.Path, entity);

            return null;
        }

        if (EntityColumns.IsSeveralColumns(member))
        {
            Invalid(
                name.Location,
                $"'{member.Name}' of '{entity}' is held by several columns, and one value is expected here; name a part of it"
            );

            return null;
        }

        return new Operand(
            MemberColumn.Of(member, convention),
            GoodbType.From(member.DslType),
            member
        )
        {
            Absence = Absence.If(member.IsNullable),
        };
    }

    // After a member, a part of the date or of the time that it holds.
    public override bool EndsInValueMember(NameExpression name) =>
        MemberAt(name, name.Segments.Count) is null
        && Enumerable.Range(1, name.Segments.Count - 1).Any(x => MemberAt(name, x) is not null);

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        new(new WrittenValueExpr(ConstantInput.Written(literal.Text, type), type), type)
        {
            IsLiteral = true,
        };

    public override string? ConstantText(Operand operand) =>
        operand.Sql is WrittenValueExpr { Input: TextConstant constant } ? constant.Text : null;

    public override Operand? Parameter(ParameterExpression parameter)
    {
        Invalid(parameter.Location, "an index takes no parameters");

        return null;
    }

    public override Operand? ListParameter(ParameterExpression parameter) => Parameter(parameter);

    public override Operand? DatabaseCall(FunctionExpression call, PredicateTranslator translator)
    {
        var called = CalledFunction.Of(call, functions);

        if (called.Function is not { } function)
        {
            if (called.Problem is { } problem)
            {
                Invalid(call.Location, problem);
            }

            return null;
        }

        if (call.Arguments.Count != function.Parameters.Count)
        {
            Invalid(
                call.Location,
                $"'{function.Name}' takes {function.Parameters.Count} argument(s), and {call.Arguments.Count} given"
            );

            return null;
        }

        var arguments = call
            .Arguments.Zip(
                function.Parameters,
                (x, parameter) => Argument(x, GoodbType.From(parameter.DslType), translator)
            )
            .OfType<SqlExpr>()
            .ToList();

        return arguments.Count < function.Parameters.Count
            ? null
            : new Operand(
                new DatabaseCallExpr(function, new EquatableArray<SqlExpr>([.. arguments])),
                GoodbType.From(function.ResultType)
            )
            {
                Absence = Absence.If(function.ResultCanBeNull),
            };
    }

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) => Report(ValueComparison.Unsupported(Subject, location, member?.Name, type, comparison));

    private SqlExpr? Argument(Expression argument, GoodbType type, PredicateTranslator translator)
    {
        if (translator.Value(argument, type) is not { } value)
        {
            return null;
        }

        if (value.Type.ConvertsTo(type))
        {
            return ArithmeticTranslator.Widened(value, type);
        }

        Invalid(argument.Location, $"a {type} is expected here, and this is a {value.TypeName}");

        return null;
    }

    private PropertyModel? MemberAt(NameExpression name, int count)
    {
        var path = name.UpTo(count).Path;

        return members.FirstOrDefault(x => x.Name == path);
    }
}
