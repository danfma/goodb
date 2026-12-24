using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks, in the order they run, that each <c>with</c> binding of a mutation holds one value (ORM045) and that
/// every member it is assigned to has its type (ORM044). Expects the commands to have passed the checks on their
/// entities and members.
/// </summary>
internal sealed class WithBindingValidator(
    string mutationName,
    string filePath,
    EntityCatalog entities,
    List<DiagnosticInfo> diagnostics
)
{
    private readonly Dictionary<string, BoundValue> _values = new(System.StringComparer.Ordinal);

    public bool Validate(CommandModel mutation, CatalogEntity root)
    {
        var isValid = true;

        foreach (var binding in mutation.Bindings)
        {
            var boundRoot = entities.Find(binding.Command.RootEntity, root.Module)!;
            isValid &= ValidateAssignments(binding.Command, boundRoot);

            if (BoundValue.Of(binding.Command, boundRoot) is { } value)
            {
                _values[binding.Name] = value;
            }
            else
            {
                isValid = Report(
                    DiagnosticDescriptors.WithBindingNotAValue,
                    binding.Name,
                    Returned(binding.Command)
                );
            }
        }

        return ValidateAssignments(mutation, root) && isValid;
    }

    private bool ValidateAssignments(CommandModel command, CatalogEntity root)
    {
        var isValid = true;

        foreach (var assignment in command.Assignments)
        {
            if (
                assignment.Value.Kind == CommandValueKind.WithRef
                && _values.TryGetValue(assignment.Value.Text, out var value)
            )
            {
                isValid &= ValidateAssignment(assignment, value, root);
            }
        }

        return isValid;
    }

    private bool ValidateAssignment(Assignment assignment, BoundValue value, CatalogEntity root)
    {
        var member = root.Model.Properties.FirstOrDefault(x => x.Name == assignment.Column);

        if (member is not null)
        {
            return value.Fits(member)
                || Mismatch(
                    assignment,
                    value,
                    member.IsNullable ? member.DslType + "?" : member.DslType
                );
        }

        var reference = root.Model.References.First(x => x.Name == assignment.Column);
        var target = entities.Target(root, reference)!;
        var key = target.Model.Properties.First(x => x.IsPrimary);
        var optional = reference.IsRequired ? string.Empty : "?";

        return value.Fits(reference, target)
            || Mismatch(
                assignment,
                value,
                $"a reference to '{target.Model.Name}{optional}' ({key.DslType})"
            );
    }

    private bool Mismatch(Assignment assignment, BoundValue value, string member) =>
        Report(
            DiagnosticDescriptors.WithBindingTypeMismatch,
            assignment.Value.Text,
            value.Describe(),
            assignment.Column,
            member
        );

    private static string Returned(CommandModel command) =>
        command.Returning?.Kind switch
        {
            ReturningKind.Entity => "a whole entity",
            ReturningKind.Projection => "a projection",
            _ => "a new row without a single primary key",
        };

    private bool Report(DiagnosticDescriptor descriptor, params string[] details)
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([mutationName, .. details])
            )
        );

        return false;
    }
}
