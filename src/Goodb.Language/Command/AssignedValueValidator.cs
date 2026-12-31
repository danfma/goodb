using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks that the literal, parameter or function alone that a mutation assigns is a value of the member's type (or,
/// for a to-one reference, a key of the matching key type — <c>ORM635</c>). A <c>with</c> binding is checked by
/// <see cref="WithBindingValidator"/>.
/// </summary>
internal sealed class AssignedValueValidator(
    CommandModel command,
    CatalogEntity root,
    EntityCatalog entities,
    List<DiagnosticInfo> diagnostics
)
{
    public bool Validate()
    {
        var isValid = true;

        // The values of '+=' and '-=', and keyed writes ('[key] ='), are typed by the translator.
        foreach (
            var assignment in command.Assignments.Where(x =>
                x.Operator == AssignmentOperator.Replace && x.Key is null
            )
        )
        {
            if (assignment.IsPartAssignment)
            {
                isValid &= ValidatePart(assignment);
                continue;
            }

            if (
                root.Model.References.FirstOrDefault(x =>
                    x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
                ) is
                { } reference
            )
            {
                isValid &= ValidateReference(assignment, reference);
                continue;
            }

            // A collection of values is typed by the translator, with what is done to it.
            if (
                TypeOf(assignment.Column, root, entities) is not { } assigned
                || ValueCollectionType.Of(assigned) is not null
            )
            {
                continue;
            }

            if (Problem(assignment, assigned, assignment.Column) is { } problem)
            {
                diagnostics.Add(problem);
                isValid = false;
            }
        }

        return isValid;
    }

    private bool ValidatePart(Assignment assignment)
    {
        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is null)
        {
            return true;
        }

        var resolved = ReferenceAssignmentShape.ResolvePart(
            root,
            reference,
            assignment.PartPath,
            entities,
            entities.Naming,
            command.Alias
        );

        if (resolved.OwnColumn is not { } column)
        {
            return true;
        }

        if (Problem(assignment, column.DslType, assignment.WrittenTarget) is { } problem)
        {
            diagnostics.Add(problem);

            return false;
        }

        return true;
    }

    private bool ValidateReference(Assignment assignment, ReferenceModel reference)
    {
        if (
            ReferenceAssignmentShape.UnwritableWholeProblem(
                root,
                entities,
                entities.Naming,
                assignment,
                command.Alias
            )
            is not null
        )
        {
            return true;
        }

        if (entities.ReferenceKeyOf(root, reference, entities.Naming) is not { } resolved)
        {
            return true;
        }

        var partHint = ReferenceAssignmentShape.FirstOwnPartHint(root, reference, entities);

        var literalAdvice = entities.HasNoSession
            ? $"assign by parts as '{command.Alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} …'"
            : $"pass a '{ReferenceAssignmentShape.ParameterSyntax(resolved)}' parameter or assign by parts "
                + $"as '{command.Alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} …'";

        var problem = assignment.Value.Kind switch
        {
            CommandValueKind.StringLiteral or CommandValueKind.NumberLiteral => Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                assignment.Value.Location,
                $"'{reference.Name}' expects a key of type '{resolved.KeyType.Name}', not a literal; {literalAdvice}"
            ),
            CommandValueKind.Parameter => ReferenceParameterProblem(
                assignment,
                reference,
                resolved
            ),
            CommandValueKind.Computed
                when assignment.Value.Tree?.Unwrapped
                    is FunctionExpression { IsOfTheDatabase: false } call => Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                call.Location,
                $"'{reference.Name}' expects a key of type '{resolved.KeyType.Name}', not '{call.Written}'"
            ),
            _ => null,
        };

        if (problem is null)
        {
            return true;
        }

        diagnostics.Add(problem);

        return false;
    }

    private DiagnosticInfo? ReferenceParameterProblem(
        Assignment assignment,
        ReferenceModel reference,
        ResolvedCatalogReferenceKey resolved
    )
    {
        var parameter = command.Parameters.FirstOrDefault(x => x.Name == assignment.Value.Text);

        if (parameter is { HoldsOneRecord: true })
        {
            return Report(
                DiagnosticDescriptors.MisplacedRecord,
                assignment.Value.Location,
                $"'{parameter.Name}' is a record, which is no value; write one of its members"
            );
        }

        if (parameter is null || parameter.IsList)
        {
            return null;
        }

        if (parameter.EntityTypeLocation is null)
        {
            var partHint = ReferenceAssignmentShape.FirstOwnPartHint(root, reference, entities);

            var paramSyntax = ReferenceAssignmentShape.ParameterSyntax(
                resolved,
                parameter.MayBeMissing
            );

            return Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                assignment.Value.Location,
                $"'{reference.Name}' expects a key of type '{resolved.KeyType.Name}', not plain '{parameter.TypeAsWritten}' parameter '{parameter.Name}'; "
                    + $"declare '{parameter.Name}' as '{paramSyntax}' or assign by parts as '{command.Alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} {parameter.Name}'"
            );
        }

        var paramEntity = parameter.KeyModule is { } keyModule
            ? entities.Find(parameter.DslType, keyModule)
            : null;

        if (paramEntity == resolved.Target && parameter.KeyTypeName == resolved.KeyType.Name)
        {
            return null;
        }

        var actual = parameter.KeyTypeName ?? parameter.DslType;

        return Report(
            DiagnosticDescriptors.IncompatibleKeyTypes,
            assignment.Value.Location,
            $"Cannot assign key '{parameter.Name}' of type '{actual}' to '{reference.Name}' (expects '{resolved.KeyType.Name}')"
        );
    }

    private DiagnosticInfo? Problem(Assignment assignment, string assigned, string memberLabel) =>
        assignment.Value.Kind switch
        {
            CommandValueKind.StringLiteral or CommandValueKind.NumberLiteral => LiteralProblem(
                assignment,
                assigned,
                memberLabel
            ),
            CommandValueKind.Parameter => ParameterProblem(assignment, assigned, memberLabel),
            // Any other computed value is for the translator to type.
            CommandValueKind.Computed
                when assignment.Value.Tree?.Unwrapped
                    is FunctionExpression { IsOfTheDatabase: false } call => CallProblem(
                call,
                assignment,
                assigned,
                memberLabel
            ),
            _ => null,
        };

    private DiagnosticInfo? LiteralProblem(
        Assignment assignment,
        string assigned,
        string memberLabel
    )
    {
        var isQuoted = assignment.Value.Kind == CommandValueKind.StringLiteral;

        if (LiteralTypes.CanBeAssigned(assignment.Value.Text, isQuoted, GoodbType.From(assigned)))
        {
            return null;
        }

        var text = assignment.Value.Text;
        var location = assignment.Value.Location;

        return assigned switch
        {
            "DateTime" => Report(DiagnosticDescriptors.NotAnInstant, location, text, memberLabel),
            "LocalDateTime" => Report(
                DiagnosticDescriptors.NotALocalDateTime,
                location,
                text,
                memberLabel
            ),
            "Decimal" => Report(DiagnosticDescriptors.NotADecimal, location, text, memberLabel),
            _ => Report(
                DiagnosticDescriptors.LiteralOfAnotherType,
                location,
                text,
                NameOf(memberLabel, assigned),
                memberLabel,
                Written(assigned)
            ),
        };
    }

    private DiagnosticInfo? ParameterProblem(
        Assignment assignment,
        string assigned,
        string memberLabel
    )
    {
        var parameter = command.Parameters.FirstOrDefault(x => x.Name == assignment.Value.Text);

        if (parameter is { HoldsOneRecord: true })
        {
            return Report(
                DiagnosticDescriptors.MisplacedRecord,
                assignment.Value.Location,
                $"'{parameter.Name}' is a record, which is no value; write one of its members"
            );
        }

        if (parameter is null || ValueFit.Holds(assigned, parameter.DslType))
        {
            return null;
        }

        return ValueComparison.CheckParameter(
                command.Name,
                assignment.Value.Location,
                memberLabel,
                assigned,
                NameOf(memberLabel, assigned),
                parameter
            )
            ?? Report(
                DiagnosticDescriptors.ParameterOfAnotherType,
                assignment.Value.Location,
                command.Name,
                parameter.TypeAsWritten,
                parameter.Name,
                memberLabel,
                NameOf(memberLabel, assigned)
            );
    }

    // A call alone is checked here, so that it is reported beside what else is wrong with the command.
    private DiagnosticInfo? CallProblem(
        FunctionExpression call,
        Assignment assignment,
        string assigned,
        string memberLabel
    )
    {
        var function = LanguageFunctions.Find(call.Name);

        // Of the functions, the clock alone has refusals of its own: the translator types what any other gives.
        if (
            function is not null
            && (
                function != LanguageFunctions.Now
                || function.ConvertsWhenAssignedTo(GoodbType.From(assigned))
            )
        )
        {
            return null;
        }

        return (function, assigned) switch
        {
            (null, _) => Report(
                DiagnosticDescriptors.InvalidOperand,
                call.Location,
                LanguageFunctions.Unknown(call.Name)
            ),
            // The function is std::now(), an instant, which each of these refusals says.
            (_, "LocalDateTime") => Report(
                DiagnosticDescriptors.NowIsNotLocal,
                call.Location,
                command.Name,
                memberLabel
            ),
            _ => Report(
                DiagnosticDescriptors.NowOfAnotherType,
                call.Location,
                command.Name,
                NameOf(memberLabel, assigned),
                memberLabel
            ),
        };
    }

    // A message names the alias the member was declared with.
    private string NameOf(string column, string type) =>
        root.Model.Properties.FirstOrDefault(x => x.Name == column)?.TypeName ?? type;

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));

    /// <summary>The DSL type of a scalar property of <paramref name="root"/>, or null for non-properties.</summary>
    public static string? TypeOf(string name, CatalogEntity root, EntityCatalog entities) =>
        root.Model.Properties.FirstOrDefault(x => x.Name == name)?.DslType;

    /// <summary>The DSL type of a scalar property or a dotted key part of a to-one reference, or null.</summary>
    public static string? TypeOf(
        string name,
        EquatableArray<string> partPath,
        CatalogEntity root,
        EntityCatalog entities
    )
    {
        if (partPath.Count == 0)
        {
            return TypeOf(name, root, entities);
        }

        var current = root;
        var member = name;

        foreach (var part in partPath)
        {
            var reference = EntityColumns
                .ToOne(current.Model)
                .FirstOrDefault(x => x.Name == member);

            if (reference is null || entities.Target(current, reference) is not { } target)
            {
                return null;
            }

            current = target;
            member = part;
        }

        return current.Model.Properties.FirstOrDefault(x => x.Name == member)?.DslType;
    }

    // How a literal of the type is written, for the diagnostic.
    private static string Written(string dslType) =>
        dslType switch
        {
            "String" => "write it in quotes",
            "Char" => "write one character in quotes",
            "Byte" or "Short" or "Int" or "Long" => "write a whole number in the range of the type",
            "Float" or "Double" => "write a number",
            "Uuid" => "write it in quotes, such as \"0f8fad5b-d9cb-469f-a165-70867728950e\"",
            "Date" => "write \"yyyy-MM-dd\"",
            "Time" => "write \"HH:mm:ss\"",
            "Json" or "JsonText" => JsonDocumentText.HowToWrite(dslType),
            _ => "pass a parameter",
        };
}
