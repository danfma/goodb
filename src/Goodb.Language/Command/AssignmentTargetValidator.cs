using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks, one assignment at a time, the member (or reference key part) it writes and that what it takes a parameter
/// from holds one value (003, 086).
/// </summary>
internal sealed class AssignmentTargetValidator(
    CommandModel command,
    CatalogEntity root,
    EntityCatalog entities
)
{
    private readonly EntityModel _entity = root.Model;

    public IReadOnlyList<DiagnosticInfo> Problems() =>
        [.. command.Assignments.SelectMany(OfAssignment)];

    /// <summary>
    /// Whether a reference that is assigned leads to no entity, which the schema reports (ORM002): there is no key to
    /// write.
    /// </summary>
    public bool WritesAReferenceWithoutKey() =>
        command.Assignments.Any(x =>
            IsSingleReference(x.Column)
            && entities.Target(
                root,
                _entity.References.First(r => r.Kind == ReferenceKind.Ref && r.Name == x.Column)
            )
                is null
        );

    /// <summary>Whether an assignment may write the key of <paramref name="reference"/>.</summary>
    public static bool IsSingle(ReferenceModel reference) => reference.Kind == ReferenceKind.Ref;

    // FR-020/021/086: the target may be a value member, a to-one reference, or an own part of a to-one reference.
    private IEnumerable<DiagnosticInfo> OfAssignment(Assignment assignment)
    {
        if (assignment.IsPartAssignment)
        {
            foreach (var problem in OfPartAssignment(assignment))
            {
                yield return problem;
            }

            yield break;
        }

        // Values that another entity holds are written there.
        if (
            _entity.References.FirstOrDefault(x => x.Name == assignment.Column) is
            { Storage.AcceptsWrites: false } read
        )
        {
            yield return Report(
                DiagnosticDescriptors.WriteOfReadValues,
                assignment.ColumnLocation!,
                read.Name,
                read.TargetEntity
            );

            yield break;
        }

        if (
            ReferenceAssignmentShape.UnwritableWholeProblem(
                root,
                entities,
                entities.Naming,
                assignment,
                command.Alias
            ) is
            { } unwritableProblem
        )
        {
            yield return Report(
                DiagnosticDescriptors.InvalidReferencePartAssignment,
                assignment.ColumnLocation ?? assignment.Location,
                unwritableProblem
            );

            yield break;
        }

        var isMember =
            _entity.Properties.Any(x => x.Name == assignment.Column)
            || IsSingleReference(assignment.Column)
            || _entity.PlaceOf(assignment.Column) == CollectionStorage.Table;

        if (!isMember)
        {
            yield return NoMember(assignment);
        }

        if (
            assignment.Value.Kind == CommandValueKind.Parameter
            && command.Parameters.Any(x => x.Name == assignment.Value.Text && x.IsList)
            // A collection takes a list, wherever it is stored.
            && _entity.PlaceOf(assignment.Column)
                is not (CollectionStorage.Column or CollectionStorage.Table)
        )
        {
            yield return Report(
                DiagnosticDescriptors.InvalidOperand,
                assignment.Value.Location,
                $"'{assignment.Value.Text}' is a list; it is only written after 'in' and 'not in'"
            );
        }
    }

    private DiagnosticInfo NoMember(Assignment assignment) =>
        entities.Functions.Written.RowMembers.Find(root, assignment.Column) is { } computed
            ? Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                assignment.ColumnLocation!,
                computed.Function.Name,
                "the target of an assignment",
                ReasonsOfNoCall.NothingHoldsIt
            )
            : Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                assignment.ColumnLocation!,
                command.Name,
                assignment.Column,
                _entity.Name
            );

    private IEnumerable<DiagnosticInfo> OfPartAssignment(Assignment assignment)
    {
        var reference = _entity.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is null)
        {
            var isKnownMember =
                _entity.Properties.Any(x => x.Name == assignment.Column)
                || _entity.References.Any(x => x.Name == assignment.Column);

            if (isKnownMember)
            {
                yield return Report(
                    DiagnosticDescriptors.InvalidReferencePartAssignment,
                    assignment.PartLocation ?? assignment.ColumnLocation ?? assignment.Location,
                    $"'{assignment.Column}' is not a to-one reference; only a reference can be assigned by parts"
                );
            }
            else
            {
                yield return NoMember(assignment);
            }

            yield break;
        }

        if (
            assignment.Key is not null
            || assignment.Operator != AssignmentOperator.Replace
            || assignment.IsCoalescing
        )
        {
            yield return Report(
                DiagnosticDescriptors.InvalidReferencePartAssignment,
                assignment.Location,
                $"'{assignment.WrittenTarget}' is part of a reference; it can only be replaced with '='"
            );

            yield break;
        }

        var resolved = ReferenceAssignmentShape.ResolvePart(
            root,
            reference,
            assignment.PartPath,
            entities,
            entities.Naming,
            command.Alias
        );

        if (resolved.Problem is { } problem)
        {
            yield return Report(
                DiagnosticDescriptors.InvalidReferencePartAssignment,
                assignment.PartLocation ?? assignment.ColumnLocation ?? assignment.Location,
                problem
            );

            yield break;
        }

        if (
            assignment.Value.Kind == CommandValueKind.Parameter
            && command.Parameters.Any(x => x.Name == assignment.Value.Text && x.IsList)
        )
        {
            yield return Report(
                DiagnosticDescriptors.InvalidOperand,
                assignment.Value.Location,
                $"'{assignment.Value.Text}' is a list; it is only written after 'in' and 'not in'"
            );
        }
    }

    private bool IsSingleReference(string name) =>
        _entity.References.Any(x => x.Name == name && IsSingle(x));

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
