using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Turns one assignment into the column it writes and the value it writes there, binding what the value needs through
/// the scope of its command. Any statement that writes a row uses it; <paramref name="hasStoredRow"/> says whether
/// there is a row whose values it can read and change.
/// </summary>
internal sealed class AssignmentTranslator(
    CatalogEntity root,
    string alias,
    EntityCatalog entities,
    NamingConvention convention,
    UnitScope scope,
    bool hasStoredRow
)
{
    /// <summary>
    /// Returns the assignment, or <see langword="null"/> after reporting through the scope why there is none. Expects
    /// the target to be a member or a single reference of the entity.
    /// </summary>
    public SqlAssignment? Translate(Assignment assignment)
    {
        var target = TargetOf(assignment.Column);

        if (ReportsNameTakenForMember(assignment, target))
        {
            return null;
        }

        return
            assignment.Value.Kind == CommandValueKind.Computed
            || assignment.Operator != AssignmentOperator.Replace
            ? Computed(assignment, target)
            : new SqlAssignment(target.Column, Bound(assignment.Value, target));
    }

    // 'p.total = total + amount' would silently take a parameter or a binding named as the member for it.
    private bool ReportsNameTakenForMember(Assignment assignment, Target target)
    {
        if (CalculationOf(assignment) is not { } calculation)
        {
            return false;
        }

        var nodes = calculation.DescendantsAndSelf().ToList();
        var taken = nodes.FirstOrDefault(x => IsNamed(x, assignment.Column));

        var readsMember = nodes
            .OfType<NameExpression>()
            .Any(x =>
                x.Segments.Count > 1
                && x.Segments[0].Text == alias
                && x.Segments[1].Text == assignment.Column
            );

        if (taken is null || readsMember)
        {
            return false;
        }

        var kind = taken is ParameterExpression ? "parameter" : "binding";
        var rename = $"give the {kind} another name";

        // Neither an insert nor a reference has a stored value to read.
        var advice =
            hasStoredRow && !target.IsReference
                ? $"write '{alias}.{assignment.Column}' for the member, or {rename}"
                : rename;

        scope.Report(
            DiagnosticDescriptors.NameTakenForMember,
            taken.Location,
            assignment.Column,
            kind,
            advice
        );

        return true;
    }

    // A value written with '=' that is more than a name alone, which is stored as it is.
    private static Expression? CalculationOf(Assignment assignment) =>
        assignment.Operator == AssignmentOperator.Replace
        && assignment.Value.Tree?.Unwrapped
            is { } value
                and not (ParameterExpression or NameExpression { Segments.Count: 1 })
            ? value
            : null;

    private bool IsNamed(Expression expression, string name) =>
        expression switch
        {
            ParameterExpression x => x.Name == name,
            NameExpression x => x.Segments[0].Text == name && scope.Unit.Bindings.ContainsKey(name),
            _ => false,
        };

    private Target TargetOf(string name)
    {
        var property = root.Model.Properties.FirstOrDefault(x => x.Name == name);

        if (property is not null)
        {
            var type = GoodbType.From(property.DslType);

            return new Target(
                NamingConventions.Resolve(property.Name, property.NameOverride, convention),
                type,
                type,
                property.IsNullable,
                IsReference: false
            );
        }

        // `alias.author = value` writes the `author_id` column with the key of the target.
        var reference = root.Model.References.First(x =>
            x.Kind == ReferenceKind.Ref && x.Name == name
        );

        return new Target(
            NamingConventions.Resolve(reference.Name, null, convention) + "_id",
            GoodbType.From(entities.Target(root, reference)!.KeyType),
            CastType: null,
            !reference.IsRequired,
            IsReference: true
        );
    }

    // A parameter, a literal or a binding is bound as a positional parameter; a native call is written inline.
    private SqlValue Bound(CommandValue value, Target target)
    {
        switch (value.Kind)
        {
            // A `with`-bound name is a method-level C# local with exactly that name, so it binds like a parameter.
            case CommandValueKind.Parameter:
            case CommandValueKind.WithRef:
                return new ParamValue(
                    scope.Add(ValueConversion.Bind(target.Type, Naming.Identifier(value.Text))),
                    target.CastType
                );
            case CommandValueKind.StringLiteral:
            case CommandValueKind.NumberLiteral:
                return new ParamValue(scope.Add(Literal(value, target.Type)), target.CastType);
            default:
                return new NativeValue(value.Text);
        }
    }

    private SqlAssignment? Computed(Assignment assignment, Target target)
    {
        if (!hasStoredRow && !CanBeInserted(assignment))
        {
            return null;
        }

        var joinsBefore = scope.Joins.Count;
        var operand = Value(assignment, target);

        if (operand is null)
        {
            return null;
        }

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Invalid(
                assignment.Location,
                "a computed value reads members of the row being changed, not through a reference"
            );

            return null;
        }

        if (operand.CanBeNull && !target.IsNullable)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is required and this value can be null"
            );

            return null;
        }

        return new SqlAssignment(
            target.Column,
            new ComputedValue(PredicateTranslator.Output(operand))
        );
    }

    private bool CanBeInserted(Assignment assignment)
    {
        var readsTheRow = assignment
            .Value.Tree?.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.Segments.Count > 1 && x.Segments[0].Text == alias);

        if (assignment.Operator == AssignmentOperator.Replace && readsTheRow != true)
        {
            return true;
        }

        scope.Invalid(
            assignment.Location,
            "an insert has no row to read, so it takes neither its members nor '+=' and '-='"
        );

        return false;
    }

    private Operand? Value(Assignment assignment, Target target)
    {
        var translator = new PredicateTranslator(scope);

        // Only a computed value is replaced here; a simple one is bound as it is.
        if (assignment.Operator == AssignmentOperator.Replace)
        {
            var computed = translator.Value(assignment.Value.Tree!, target.Type);

            return Converted(computed, assignment, target);
        }

        if (target.IsReference)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is a reference; it can only be replaced, with '='"
            );

            return null;
        }

        if (assignment.Value.Kind == CommandValueKind.NativeCall)
        {
            scope.Invalid(
                assignment.Location,
                $"std::{assignment.Value.Text}() is not a value to add; it is only assigned with '='"
            );

            return null;
        }

        var member = new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, assignment.Location),
                new NameSegment(assignment.Column, assignment.Location),
            ]),
            assignment.Location
        );

        return translator.Compound(
            member,
            assignment.Operator == AssignmentOperator.Add
                ? ArithmeticOperator.Add
                : ArithmeticOperator.Subtract,
            assignment.Value.Tree ?? Tree(assignment),
            assignment.Location
        );
    }

    private Operand? Converted(Operand? value, Assignment assignment, Target target)
    {
        if (value is null)
        {
            return null;
        }

        var targetName = new Operand(value.Sql, target.Type) { Input = assignment.Column };

        if (value.Type.MixesInstantWith(target.Type))
        {
            scope.Mixed(value, targetName, assignment.Location);
            return null;
        }

        if (!value.Type.ConvertsTo(target.Type))
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is a {target.Type} and this value is a {value.Type}, which C# does not convert without a cast"
            );

            return null;
        }

        return value;
    }

    // The simple values of '+=' and '-=' as the expression they were written as.
    private static Expression Tree(Assignment assignment)
    {
        var value = assignment.Value;
        var location = value.Location ?? assignment.Location;

        return value.Kind switch
        {
            CommandValueKind.Parameter => new ParameterExpression(value.Text, location),
            CommandValueKind.WithRef => new NameExpression(
                new EquatableArray<NameSegment>([new NameSegment(value.Text, location)]),
                location
            ),
            CommandValueKind.StringLiteral => new LiteralExpression(
                LiteralKind.Text,
                value.Text,
                location
            ),
            CommandValueKind.NumberLiteral => new LiteralExpression(
                LiteralKind.Number,
                value.Text,
                location
            ),
            _ => throw new System.NotSupportedException($"'{value.Text}' is not a value to add"),
        };
    }

    // A literal is converted to the type of its column at build time, so that it is bound like any other value of
    // that type: a DateTime goes in UTC, a LocalDateTime as written, and a Decimal is never a double.
    private static string Literal(CommandValue value, string valueType)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;

        if (valueType == "DateTime" && InstantLiteral.TryParse(value.Text, out var ticks))
        {
            return $"new global::System.DateTime({ticks.ToString(invariant)}L, global::System.DateTimeKind.Utc)";
        }

        if (
            valueType == "LocalDateTime"
            && LocalDateTimeLiteral.TryParse(value.Text, out var local)
        )
        {
            var clock = $"new global::System.DateTime({local.ToString(invariant)}L)";

            return ValueConversion.Bind(valueType, clock);
        }

        if (valueType == "Decimal" && DecimalLiteral.TryParse(value.Text, out var number))
        {
            return number.ToString(invariant) + "m";
        }

        return value.Kind == CommandValueKind.StringLiteral
            ? SymbolDisplay.FormatLiteral(value.Text, quote: true)
            : value.Text;
    }

    /// <summary>The column an assignment writes, and what its values have to be.</summary>
    /// <param name="Column">The database name.</param>
    /// <param name="Type">The type of its values.</param>
    /// <param name="CastType">The type a bound parameter is cast to; a reference's key never needs one.</param>
    /// <param name="IsNullable">Whether it takes NULL.</param>
    /// <param name="IsReference">Whether it holds the key of a reference.</param>
    private sealed record Target(
        string Column,
        GoodbType Type,
        GoodbType? CastType,
        bool IsNullable,
        bool IsReference
    );
}
