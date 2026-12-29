using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks, one assignment at a time, the member it writes and that what it takes a parameter from holds one value.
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
            && AssignedValueValidator.TypeOf(x.Column, root, entities) is null
        );

    /// <summary>Whether an assignment may write the key of <paramref name="reference"/>.</summary>
    public static bool IsSingle(ReferenceModel reference) => reference.Kind == ReferenceKind.Ref;

    // FR-020/021: the target may be a value member or a single reference ('alias.ref = expr' writes its key).
    private IEnumerable<DiagnosticInfo> OfAssignment(Assignment assignment)
    {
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
            ReferenceAssignmentShape.UnwritableProblem(
                root,
                entities,
                entities.Naming,
                assignment.Column
            ) is
            { } unwritableProblem
        )
        {
            yield return Report(
                DiagnosticDescriptors.InvalidOperand,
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
            yield return Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                assignment.ColumnLocation!,
                command.Name,
                assignment.Column,
                _entity.Name
            );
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

    private bool IsSingleReference(string name) =>
        _entity.References.Any(x => x.Name == name && IsSingle(x));

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
