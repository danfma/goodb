using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The names of a query or a mutation: its alias, parameters and <c>with</c> bindings. It collects the joins that the
/// expressions need and the C# expression of every value they bind, in the order of the SQL parameter numbers.
/// </summary>
internal sealed class UnitScope(UnitContext unit, List<DiagnosticInfo> diagnostics)
    : PredicateScope(diagnostics)
{
    private readonly List<SqlBind> _binds = [];

    public IReadOnlyList<SqlBind> Binds => _binds;

    /// <summary>The <c>when</c> parameters of the clause being translated.</summary>
    public IReadOnlyList<string> Guards { get; set; } = [];

    public List<SqlJoin> Joins { get; } = [];

    public override Operand? Name(NameExpression name)
    {
        var first = name.Segments[0];

        if (name.Segments.Count == 1)
        {
            return Bare(first);
        }

        if (first.Text != unit.Alias)
        {
            Report(DiagnosticDescriptors.UndeclaredAlias, first.Location, first.Text);
            return null;
        }

        var path = NavigationPath.Resolve(
            unit.Root,
            [.. name.Segments.Skip(1).Select(x => x.Text)],
            unit.Entities,
            out var failure
        );

        if (path is null)
        {
            ReportPath(name, failure!, unit.Name);
            return null;
        }

        if (path.Hops.Count > 0 && !unit.AllowsNavigation)
        {
            Report(
                DiagnosticDescriptors.NavigatedWriteFilter,
                name.Location,
                unit.Name,
                string.Join(".", name.Segments.Skip(1).Select(x => x.Text)),
                unit.Root.Name
            );
            return null;
        }

        var alias = JoinPath.Add(path, unit.Alias, Joins, unit.Convention);
        var column = NamingConventions.Resolve(
            path.Member.Name,
            path.Member.NameOverride,
            unit.Convention
        );

        return new Operand(
            new ColumnExpr(unit.QualifiesRoot ? alias : null, column),
            GoodbType.From(path.Member.DslType),
            path.Member
        );
    }

    public override Operand? Parameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { IsList: true } => Refuse(
                parameter,
                $"'@{parameter.Name}' is a list; it is only written after 'in' and 'not in'"
            ),
            var declared => Bound(declared),
        };

    public override Operand? ListParameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { IsList: false } declared => Refuse(
                parameter,
                $"'@{parameter.Name}' is not a list; declare it as 'List<{declared.DslType}>'"
            ),
            var declared => Bound(declared),
        };

    private QueryParameter? Declared(ParameterExpression parameter)
    {
        var declared = unit.Parameters.FirstOrDefault(x => x.Name == parameter.Name);

        if (declared is null)
        {
            Report(
                DiagnosticDescriptors.UnknownQueryParameter,
                parameter.Location,
                unit.Name,
                parameter.Name
            );
        }

        return declared;
    }

    private Operand? Refuse(ParameterExpression parameter, string message)
    {
        Invalid(parameter.Location, message);
        return null;
    }

    private Operand Bound(QueryParameter declared)
    {
        // An optional value type is only read under its 'when', where it has a value.
        var isNullableValue =
            declared.IsOptional
            && !declared.IsList
            && declared.ClrType is not ("string" or "byte[]");
        var name = Naming.Identifier(declared.Name);

        return Bind(
            isNullableValue ? name + ".Value" : name,
            GoodbType.From(declared.DslType),
            declared.IsList
        );
    }

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        Bind(CSharpLiteral(literal.Text, type), type);

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) =>
        Diagnostics.Add(
            ValueComparison.Unsupported(unit.Name, location, member?.Name, type, comparison)
        );

    private Operand? Bare(NameSegment segment)
    {
        if (unit.Bindings.TryGetValue(segment.Text, out var binding))
        {
            if (binding is { } type)
            {
                return Bind(Naming.Identifier(segment.Text), type);
            }

            Invalid(segment.Location, $"the result of '{segment.Text}' is not a single value");
        }
        else if (unit.Parameters.Any(x => x.Name == segment.Text))
        {
            Report(DiagnosticDescriptors.UnprefixedParameter, segment.Location, segment.Text);
        }
        else if (segment.Text == unit.Alias)
        {
            Invalid(segment.Location, $"'{segment.Text}' is a row; compare one of its members");
        }
        else
        {
            Report(DiagnosticDescriptors.UnqualifiedMember, segment.Location, segment.Text);
        }

        return null;
    }

    private Operand Bind(string value, GoodbType type, bool isList = false)
    {
        _binds.Add(new SqlBind(value, Guards, isList));

        return new Operand(new ParamExpr(unit.ParameterOffset + _binds.Count, type), type);
    }

    private static string CSharpLiteral(string text, GoodbType type) =>
        type.Name switch
        {
            "Byte" => "(byte)" + text,
            "Short" => "(short)" + text,
            "Long" => text + "L",
            "Float" => text + "f",
            "Double" => text + "d",
            "Decimal" => text + "m",
            "Int" or "Bool" => text,
            "Char" => SymbolDisplay.FormatLiteral(text[0], quote: true),
            _ => SymbolDisplay.FormatLiteral(text, quote: true),
        };
}

/// <summary>What a unit declares, for the expressions written in it.</summary>
/// <param name="Name">The unit, as diagnostics name it.</param>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Root">The entity of the row.</param>
/// <param name="Parameters">The declared parameters.</param>
/// <param name="Entities">Every entity, with its database schema.</param>
/// <param name="Convention">The naming convention.</param>
internal sealed record UnitContext(
    string Name,
    string Alias,
    EntityModel Root,
    EquatableArray<QueryParameter> Parameters,
    IReadOnlyDictionary<string, (EntityModel Entity, string Schema)> Entities,
    NamingConvention Convention
)
{
    /// <summary>The <c>with</c> bindings in scope; the type is null when the result is not a single value.</summary>
    public IReadOnlyDictionary<string, GoodbType?> Bindings { get; init; } =
        new Dictionary<string, GoodbType?>();

    /// <summary>How many parameters the statement numbers before those of its conditions.</summary>
    public int ParameterOffset { get; init; }

    public bool AllowsNavigation { get; init; } = true;

    /// <summary>Whether the statement reads its row under the alias, as a statement with joins does.</summary>
    public bool QualifiesRoot { get; init; }
}
