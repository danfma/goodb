using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The SQL of a <c>check</c> constraint: the same expression rules as <c>where</c> (016 FR-008).</summary>
internal static class CheckDefinition
{
    /// <summary>
    /// The dialect-neutral definition that goes into the database and the schema snapshot, or
    /// <see langword="null"/> after adding to <paramref name="diagnostics"/> why there is none.
    /// </summary>
    public static string? Write(
        ConstraintModel constraint,
        EntityModel entity,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (constraint.Check is not { } expression)
        {
            return null;
        }

        var scope = new Scope(constraint, entity, convention, diagnostics);
        var condition = new PredicateTranslator(scope).Condition(expression);

        return condition is null ? null : CheckSqlWriter.Write(condition);
    }

    // Inside a check a name is a member of the entity, and a literal is part of the definition.
    private sealed class Scope(
        ConstraintModel constraint,
        EntityModel entity,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    ) : PredicateScope(diagnostics)
    {
        public override bool DatabaseParsesText => true;

        public override Operand? Name(NameExpression name)
        {
            if (name.Segments.Count > 1)
            {
                Invalid(
                    name.Location,
                    "relationship navigation is not allowed in a check expression"
                );
                return null;
            }

            var segment = name.Segments[0];
            var member = entity.Properties.FirstOrDefault(x => x.Name == segment.Text);

            if (member is null)
            {
                Report(
                    DiagnosticDescriptors.ConstraintUnknownMember,
                    segment.Location,
                    segment.Text,
                    entity.Name
                );
                return null;
            }

            var column = NamingConventions.Resolve(member.Name, member.NameOverride, convention);

            return new Operand(
                new ColumnExpr(null, column),
                GoodbType.From(member.DslType),
                member
            );
        }

        public override Operand? Parameter(ParameterExpression parameter)
        {
            Invalid(parameter.Location, "a check takes no parameters");
            return null;
        }

        public override Operand? ListParameter(ParameterExpression parameter) =>
            Parameter(parameter);

        public override Operand Literal(LiteralExpression literal, GoodbType type) =>
            new(new LiteralExpr(literal.Kind, literal.Text), type);

        public override void Unsupported(
            PropertyModel? member,
            GoodbType type,
            ComparisonOperator comparison,
            LocationInfo location
        ) =>
            Report(
                DiagnosticDescriptors.ConstraintTypeMismatch,
                constraint.Location,
                "check",
                member?.Name ?? "a literal",
                type
            );
    }
}
