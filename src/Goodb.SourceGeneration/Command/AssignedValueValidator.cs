using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks that the literal, parameter or native call a mutation assigns is a value of the member's type. A
/// <c>with</c> binding is checked by <see cref="WithBindingValidator"/>.
/// </summary>
internal sealed class AssignedValueValidator(
    CommandModel command,
    CatalogEntity root,
    EntityCatalog entities,
    string filePath,
    List<DiagnosticInfo> diagnostics
)
{
    public bool Validate()
    {
        var isValid = true;

        // The values of '+=' and '-=' are not written as they are; the translator types them with their operator.
        foreach (
            var assignment in command.Assignments.Where(x =>
                x.Operator == AssignmentOperator.Replace
            )
        )
        {
            if (TypeOf(assignment.Column, root, entities) is not { } assigned)
            {
                continue;
            }

            if (Problem(assignment, assigned) is { } problem)
            {
                diagnostics.Add(problem);
                isValid = false;
            }
        }

        return isValid;
    }

    private DiagnosticInfo? Problem(Assignment assignment, string assigned) =>
        assignment.Value.Kind switch
        {
            CommandValueKind.StringLiteral or CommandValueKind.NumberLiteral => LiteralProblem(
                assignment,
                assigned
            ),
            CommandValueKind.Parameter => ParameterProblem(assignment, assigned),
            CommandValueKind.NativeCall => NativeCallProblem(assignment, assigned),
            _ => null,
        };

    private DiagnosticInfo? LiteralProblem(Assignment assignment, string assigned)
    {
        var isQuoted = assignment.Value.Kind == CommandValueKind.StringLiteral;

        if (LiteralTypes.CanBeAssigned(assignment.Value.Text, isQuoted, GoodbType.From(assigned)))
        {
            return null;
        }

        var text = assignment.Value.Text;

        var problem = assigned switch
        {
            "DateTime" => Report(DiagnosticDescriptors.NotAnInstant, text, assignment.Column),
            "LocalDateTime" => Report(
                DiagnosticDescriptors.NotALocalDateTime,
                text,
                assignment.Column
            ),
            "Decimal" => Report(DiagnosticDescriptors.NotADecimal, text, assignment.Column),
            _ => Report(
                DiagnosticDescriptors.LiteralOfAnotherType,
                text,
                NameOf(assignment.Column, assigned),
                assignment.Column,
                Written(assigned)
            ),
        };

        return problem with
        {
            Location = assignment.Value.Location,
        };
    }

    private DiagnosticInfo? ParameterProblem(Assignment assignment, string assigned)
    {
        var parameter = command.Parameters.FirstOrDefault(x => x.Name == assignment.Value.Text);

        if (parameter is null || Holds(assigned, parameter.DslType))
        {
            return null;
        }

        return ValueComparison.CheckParameter(
                command.Name,
                filePath,
                assignment.Column,
                assigned,
                NameOf(assignment.Column, assigned),
                parameter
            )
            ?? Report(
                DiagnosticDescriptors.ParameterOfAnotherType,
                command.Name,
                parameter.DslType,
                parameter.Name,
                assignment.Column,
                NameOf(assignment.Column, assigned)
            );
    }

    // std::now() is the only function, and it is an instant.
    private DiagnosticInfo? NativeCallProblem(Assignment assignment, string assigned)
    {
        var problem = (assignment.Value.Text, assigned) switch
        {
            (not "now", _) => Report(
                DiagnosticDescriptors.UnknownFunction,
                command.Name,
                assignment.Value.Text
            ),
            // A String takes the instant as the text each database writes it.
            (_, "DateTime" or "String") => null,
            (_, "LocalDateTime") => Report(
                DiagnosticDescriptors.NowIsNotLocal,
                command.Name,
                assignment.Column
            ),
            _ => Report(
                DiagnosticDescriptors.NowOfAnotherType,
                command.Name,
                NameOf(assignment.Column, assigned),
                assignment.Column
            ),
        };

        return problem is null ? null : problem with { Location = assignment.Value.Location };
    }

    // A message names the alias the member was declared with. A reference is assigned a key, whose type is said.
    private string NameOf(string column, string type) =>
        root.Model.Properties.FirstOrDefault(x => x.Name == column)?.TypeName ?? type;

    private DiagnosticInfo Report(DiagnosticDescriptor descriptor, params string[] args) =>
        new(
            descriptor,
            new LocationInfo(filePath, default, default),
            new EquatableArray<string>(args)
        );

    /// <summary>
    /// The type of what an assignment to <paramref name="name"/> writes; null when it is neither a member nor a single
    /// reference.
    /// </summary>
    public static string? TypeOf(string name, CatalogEntity root, EntityCatalog entities)
    {
        if (root.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return property.DslType;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == name
        );

        return reference is null ? null : entities.Target(root, reference)?.KeyType;
    }

    // The member's own type, or a narrower number of the same family, which loses nothing on either database.
    private static bool Holds(string memberType, string valueType) =>
        memberType == valueType
        || (memberType, valueType)
            is
                ("Short", "Byte")
                or
                ("Int", "Byte" or "Short")
                or
                ("Long", "Byte" or "Short" or "Int")
                or
                ("Double", "Float");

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
