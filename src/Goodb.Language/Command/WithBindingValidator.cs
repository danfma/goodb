using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks, in the order they run, that each <c>with</c> binding of a mutation holds one value (ORM045) and that
/// every member it is assigned to has its type (ORM044 / ORM635 / ORM637). Expects the commands to have passed the
/// checks on their entities and members.
/// </summary>
internal sealed class WithBindingValidator(
    string mutationName,
    string moduleName,
    EntityCatalog entities,
    NamingConvention convention,
    ConflictTargets targets,
    List<DiagnosticInfo> diagnostics
)
{
    private readonly Dictionary<string, BoundValue> _values = new(System.StringComparer.Ordinal);

    /// <summary>Checks what the bindings of the mutation hold and what each is assigned to in a later one.</summary>
    public bool ValidateInBindings(CommandModel mutation) => Validate(mutation.Preceding);

    /// <summary>As <see cref="ValidateInBindings"/>, of those that follow the main statement (110).</summary>
    public bool ValidateAfterMain(CommandModel mutation) => Validate(mutation.Following);

    private bool Validate(EquatableArray<PrecedingCommand> commands)
    {
        var isValid = true;

        foreach (var preceding in commands)
        {
            var boundRoot = CommandRoots.Of(preceding.Command, moduleName, entities)!;
            isValid &= ValidateAssignments(preceding.Command, boundRoot);

            // What a command without a name returns is dropped, whatever it is.
            if (preceding.Binding is not { } name)
            {
                continue;
            }

            if (
                BoundValue.Of(
                    preceding.Command,
                    boundRoot,
                    moduleName,
                    entities,
                    entities.Naming
                ) is
                { } value
            )
            {
                _values[name] = value with { Alias = preceding.Command.Alias };
            }
            else
            {
                isValid = Report(
                    DiagnosticDescriptors.WithBindingNotAValue,
                    preceding.NameLocation!,
                    name,
                    Returned(preceding.Command),
                    Advised(preceding.Command, boundRoot)
                );
            }
        }

        return isValid;
    }

    /// <summary>
    /// Checks what the bindings are assigned to in the main statement, once <see cref="ValidateInBindings"/> read them.
    /// </summary>
    public bool ValidateInMain(CommandModel mutation, CatalogEntity root) =>
        ValidateAssignments(mutation, root);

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
                && !targets
                    .Of(command.Conflict!, root)
                    .MeetsWhenMissing(assignment.WrittenTarget, root, entities, convention)
            )
            {
                isValid = Report(
                    DiagnosticDescriptors.InvalidMatchedByOrElse,
                    assignment.Value.Location,
                    ConflictClause.MissingKeyValue(assignment.WrittenTarget)
                );
            }
        }

        foreach (var assignment in command.WrittenValues)
        {
            if (
                assignment.Value.Kind == CommandValueKind.WithRef
                && _values.TryGetValue(assignment.Value.Text, out var value)
            )
            {
                isValid &= ValidateAssignment(command, assignment, value, root);
            }
            else if (ReportsPrimaryKeyForOtherKey(command, assignment, root))
            {
                isValid = false;
            }
        }

        return isValid;
    }

    // A binding that holds a primary key inside a computed/parenthesized expression is not what a reference by another
    // key holds (086 — ORM637).
    private bool ReportsPrimaryKeyForOtherKey(
        CommandModel command,
        Assignment assignment,
        CatalogEntity root
    )
    {
        if (assignment.IsPartAssignment || assignment.Key is not null)
        {
            return false;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (
            reference is null
            || ReferenceAssignmentShape.UnwritableWholeProblem(
                root,
                entities,
                entities.Naming,
                assignment,
                command.Alias
            )
                is not null
            || entities.ReferenceKeyOf(root, reference, entities.Naming) is not { } resolved
            || resolved.KeyType.IsPrimary
        )
        {
            return false;
        }

        foreach (var given in ReferredKey.NamesGiven(assignment.Value.Tree))
        {
            if (_values.TryGetValue(given.Path, out var bound) && bound.KeyOf == resolved.Target)
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.InsertBindingKeyMismatch,
                        given.Location,
                        new EquatableArray<string>([
                            given.Path,
                            resolved.Target.Model.Name,
                            EntityKeyProperties.TypeName(resolved.Target.Model.Name),
                            reference.Name,
                            resolved.KeyType.Name,
                        ])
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

    private bool ValidateAssignment(
        CommandModel command,
        Assignment assignment,
        BoundValue value,
        CatalogEntity root
    )
    {
        if (assignment.IsPartAssignment)
        {
            return ValidatePartAssignment(command, assignment, value, root);
        }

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

        return ValidateReferenceAssignment(command, assignment, value, root, reference);
    }

    private bool ValidateReferenceAssignment(
        CommandModel command,
        Assignment assignment,
        BoundValue value,
        CatalogEntity root,
        ReferenceModel reference
    )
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

        // The schema says that there is no such entity, or the reference has no valid key.
        if (entities.ReferenceKeyOf(root, reference, entities.Naming) is not { } resolved)
        {
            return true;
        }

        if (value.KeyOf == resolved.Target)
        {
            return ValidateSameTargetKeyBinding(assignment, value, reference, resolved);
        }

        if (value.KeyOf is { } otherEntity)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.IncompatibleKeyTypes,
                    assignment.Value.Location,
                    new EquatableArray<string>([
                        $"Cannot assign binding '{assignment.Value.Text}' of type '{EntityKeyProperties.TypeName(otherEntity.Model.Name)}' "
                            + $"to '{reference.Name}' (expects '{resolved.KeyType.Name}')",
                    ])
                )
            );

            return false;
        }

        if (value.IsRowCount)
        {
            return Mismatch(
                assignment,
                value,
                ExpectedReferenceDescription(reference, resolved.KeyType)
            );
        }

        var partHint = ReferenceAssignmentShape.FirstOwnPartHint(root, reference, entities);

        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                assignment.Value.Location,
                new EquatableArray<string>([
                    $"'{reference.Name}' expects a key of type '{resolved.KeyType.Name}', not plain '{value.DeclaredType}' binding '{assignment.Value.Text}'; "
                        + $"assign by parts as '{command.Alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} {assignment.Value.Text}'",
                ])
            )
        );

        return false;
    }

    private bool ValidateSameTargetKeyBinding(
        Assignment assignment,
        BoundValue value,
        ReferenceModel reference,
        ResolvedCatalogReferenceKey resolved
    )
    {
        if (!resolved.KeyType.IsPrimary)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.InsertBindingKeyMismatch,
                    assignment.Value.Location,
                    new EquatableArray<string>([
                        assignment.Value.Text,
                        resolved.Target.Model.Name,
                        EntityKeyProperties.TypeName(resolved.Target.Model.Name),
                        reference.Name,
                        resolved.KeyType.Name,
                    ])
                )
            );

            return false;
        }

        return value.Fits(reference, resolved.Target, resolved.KeyType)
            || Mismatch(
                assignment,
                value,
                ExpectedReferenceDescription(reference, resolved.KeyType)
            );
    }

    private bool ValidatePartAssignment(
        CommandModel command,
        Assignment assignment,
        BoundValue value,
        CatalogEntity root
    )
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

        return value.FitsColumn(column, !reference.IsRequired)
            || Mismatch(
                assignment,
                value,
                !reference.IsRequired ? column.DslType + "?" : column.DslType
            );
    }

    private bool Mismatch(Assignment assignment, BoundValue value, string member) =>
        Report(
            DiagnosticDescriptors.WithBindingTypeMismatch,
            assignment.Value.Location,
            assignment.Value.Text,
            value.Describe(),
            assignment.WrittenTarget,
            member
        );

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

    private static string ExpectedReferenceDescription(
        ReferenceModel reference,
        EntityKeyType keyType
    ) =>
        $"a reference to '{reference.TypeName}{(reference.IsRequired ? string.Empty : "?")}' ('{keyType.Name}')";

    private static string Returned(CommandModel command) =>
        command.ReturnsRowList
            ? "a list of rows"
            : command.Returning?.Kind switch
            {
                ReturningKind.Entity => "a whole entity",
                ReturningKind.Projection => "a projection",
                ReturningKind.Scalar => "a key that is not the primary one",
                _ => "a new row without a primary key",
            };

    private string Advised(CommandModel command, CatalogEntity root)
    {
        var word = command.Kind == CommandKind.Insert ? "returning" : "returning one";

        return command.Returning is { Kind: ReturningKind.Scalar } returning
            ? $"{word} {AdvisedValue(command, returning.Members[0], root)}"
            : $"{word} {command.Alias}.<member>";
    }

    // One row of a key that no binding takes has to give a part of it.
    private string AdvisedValue(CommandModel command, SelectedMember member, CatalogEntity root)
    {
        var written = member.WrittenOf(command.Alias);

        if (command.ReturnsRowList)
        {
            return written;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            member.Path is null && x.Name == member.Name
        );

        return reference is null
            ? $"{written}.<member>"
            : $"{written}.{ReferenceAssignmentShape.FirstOwnPartHint(root, reference, entities)}";
    }
}
