using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks, in the order they run, that each <c>with</c> binding of a mutation holds one value (ORM045) and that
/// every member it is assigned to has its type (ORM044). Expects the commands to have passed the checks on their
/// entities and members.
/// </summary>
internal sealed class WithBindingValidator(
    string mutationName,
    string moduleName,
    EntityCatalog entities,
    List<DiagnosticInfo> diagnostics
)
{
    private readonly Dictionary<string, BoundValue> _values = new(System.StringComparer.Ordinal);

    public bool Validate(CommandModel mutation, CatalogEntity root)
    {
        var isValid = true;

        foreach (var preceding in mutation.Preceding)
        {
            var boundRoot = entities.Find(preceding.Command.RootEntity, moduleName)!;
            isValid &= ValidateAssignments(preceding.Command, boundRoot);

            // What a command without a name returns is dropped, whatever it is.
            if (preceding.Binding is not { } name)
            {
                continue;
            }

            if (BoundValue.Of(preceding.Command, boundRoot) is { } value)
            {
                _values[name] = value with { Alias = preceding.Command.Alias };
            }
            else
            {
                isValid = Report(
                    DiagnosticDescriptors.WithBindingNotAValue,
                    preceding.NameLocation!,
                    name,
                    Returned(preceding.Command)
                );
            }
        }

        return ValidateAssignments(mutation, root) && isValid;
    }

    private bool ValidateAssignments(CommandModel command, CatalogEntity root)
    {
        var isValid = true;

        var keyValues = command.Assignments.Take(command.Conflict?.MatchedByAssignmentCount ?? 0);

        foreach (var assignment in keyValues)
        {
            if (
                NameOf(assignment.Value) is { } name
                && _values.TryGetValue(name, out var bound)
                && bound.IsNullable
            )
            {
                isValid = Report(
                    DiagnosticDescriptors.InvalidMatchedByOrElse,
                    assignment.Value.Location,
                    ConflictClause.MissingKeyValue(assignment.Column)
                );
            }
        }

        foreach (var assignment in command.WrittenValues)
        {
            if (ReportsPrimaryKeyForOtherKey(assignment, root))
            {
                isValid = false;
            }
            else if (
                assignment.Value.Kind == CommandValueKind.WithRef
                && _values.TryGetValue(assignment.Value.Text, out var value)
            )
            {
                isValid &= ValidateAssignment(assignment, value, root);
            }
        }

        return isValid;
    }

    // A binding that holds a primary key is not what a reference by another key holds, however it is written (086).
    private bool ReportsPrimaryKeyForOtherKey(Assignment assignment, CatalogEntity root)
    {
        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is null || assignment.Key is not null)
        {
            return false;
        }

        var value = assignment.Value;

        var given =
            value.Kind == CommandValueKind.WithRef
                ? [(Name: value.Text, value.Location)]
                : ReferredKey.NamesGiven(value.Tree).Select(x => (Name: x.Path, x.Location));

        foreach (var (name, location) in given)
        {
            if (
                _values.TryGetValue(name, out var bound)
                && ReferredKey.PrimaryKeyRefusal(
                    root,
                    reference,
                    name,
                    bound.KeyOf,
                    bound.Alias,
                    entities,
                    entities.Naming
                )
                    is { } refusal
            )
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.InvalidOperand,
                        location,
                        new EquatableArray<string>([refusal])
                    )
                );

                return true;
            }
        }

        return false;
    }

    // The binding that a value is, in parentheses or not.
    private static string? NameOf(CommandValue value) =>
        value.Kind == CommandValueKind.WithRef ? value.Text
        : value.Tree?.Unwrapped is NameExpression { Segments.Count: 1 } name ? name.Path
        : null;

    private bool ValidateAssignment(Assignment assignment, BoundValue value, CatalogEntity root)
    {
        // The translator types what a collection that the entity stores itself takes, item by item.
        if (
            root.Model.PlaceOf(assignment.Column)
            is CollectionStorage.Column
                or CollectionStorage.Table
        )
        {
            return true;
        }

        var member = root.Model.Properties.FirstOrDefault(x => x.Name == assignment.Column);

        if (member is not null)
        {
            return value.Fits(member)
                || Mismatch(
                    assignment,
                    value,
                    member.IsNullable ? member.TypeName + "?" : member.TypeName
                );
        }

        var reference = root.Model.References.First(x => x.Name == assignment.Column);

        // The schema says that there is no such entity.
        if (entities.Target(root, reference) is not { } target)
        {
            return true;
        }

        var optional = reference.IsRequired ? string.Empty : "?";

        var type =
            AssignedValueValidator.TypeOf(assignment.Column, root, entities) ?? target.KeyType;

        return value.Fits(reference, target, type)
            || Mismatch(
                assignment,
                value,
                $"a reference to '{reference.TypeName}{optional}' ({type})"
            );
    }

    private bool Mismatch(Assignment assignment, BoundValue value, string member) =>
        Report(
            DiagnosticDescriptors.WithBindingTypeMismatch,
            assignment.Value.Location,
            assignment.Value.Text,
            value.Describe(),
            assignment.Column,
            member
        );

    private static string Returned(CommandModel command) =>
        command.Take is not null
            ? "a list of rows"
            : command.Returning?.Kind switch
            {
                ReturningKind.Entity => "a whole entity",
                ReturningKind.Projection => "a projection",
                _ => "a new row without a single primary key",
            };

    private bool Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] details
    )
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                location,
                new EquatableArray<string>([mutationName, .. details])
            )
        );

        return false;
    }
}
