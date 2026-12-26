using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks that the literal, parameter or function alone that a mutation assigns is a value of the member's type. A
/// <c>with</c> binding is checked by <see cref="WithBindingValidator"/>.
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

        // The values of '+=' and '-=' are not written as they are; the translator types them with their operator.
        foreach (
            var assignment in command.Assignments.Where(x =>
                x.Operator == AssignmentOperator.Replace
            )
        )
        {
            // A collection of values is typed by the translator, with what is done to it.
            if (
                TypeOf(assignment.Column, root, entities) is not { } assigned
                || ValueCollectionType.Of(assigned) is not null
            )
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
            // Any other computed value is for the translator to type.
            CommandValueKind.Computed
                when assignment.Value.Tree?.Unwrapped
                    is FunctionExpression { IsOfTheDatabase: false } call => CallProblem(
                call,
                assignment,
                assigned
            ),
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
        var location = assignment.Value.Location;

        return assigned switch
        {
            "DateTime" => Report(
                DiagnosticDescriptors.NotAnInstant,
                location,
                text,
                assignment.Column
            ),
            "LocalDateTime" => Report(
                DiagnosticDescriptors.NotALocalDateTime,
                location,
                text,
                assignment.Column
            ),
            "Decimal" => Report(
                DiagnosticDescriptors.NotADecimal,
                location,
                text,
                assignment.Column
            ),
            _ => Report(
                DiagnosticDescriptors.LiteralOfAnotherType,
                location,
                text,
                NameOf(assignment.Column, assigned),
                assignment.Column,
                Written(assigned)
            ),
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
                assignment.Value.Location,
                assignment.Column,
                assigned,
                NameOf(assignment.Column, assigned),
                parameter
            )
            ?? Report(
                DiagnosticDescriptors.ParameterOfAnotherType,
                assignment.Value.Location,
                command.Name,
                parameter.DslType,
                parameter.Name,
                assignment.Column,
                NameOf(assignment.Column, assigned)
            );
    }

    // A call alone is checked here, so that it is reported beside what else is wrong with the command.
    private DiagnosticInfo? CallProblem(
        FunctionExpression call,
        Assignment assignment,
        string assigned
    )
    {
        var function = NativeFunction.Find(call.Library, call.Name);

        if (function?.ConvertsWhenAssignedTo(GoodbType.From(assigned)) == true)
        {
            return null;
        }

        return (function, assigned) switch
        {
            (null, _) => Report(
                DiagnosticDescriptors.InvalidOperand,
                call.Location,
                NativeFunction.Unknown(call.Library!, call.Name)
            ),
            // The function is std::now(), an instant, which each of these refusals says.
            (_, "LocalDateTime") => Report(
                DiagnosticDescriptors.NowIsNotLocal,
                call.Location,
                command.Name,
                assignment.Column
            ),
            _ => Report(
                DiagnosticDescriptors.NowOfAnotherType,
                call.Location,
                command.Name,
                NameOf(assignment.Column, assigned),
                assignment.Column
            ),
        };
    }

    // A message names the alias the member was declared with. A reference is assigned a key, whose type is said.
    private string NameOf(string column, string type) =>
        root.Model.Properties.FirstOrDefault(x => x.Name == column)?.TypeName ?? type;

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));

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
    public static bool Holds(string memberType, string valueType) =>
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
