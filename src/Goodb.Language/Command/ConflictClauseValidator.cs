using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks the <c>on conflict</c> of an insert as a whole (023). The values its block assigns are checked like any
/// other assignment.
/// </summary>
internal sealed class ConflictClauseValidator(
    CommandModel command,
    ConflictClause conflict,
    CatalogEntity root,
    EntityCatalog entities,
    NamingConvention convention,
    string module,
    bool isBound = false,
    bool isPreceding = false
)
{
    private readonly EntityModel _entity = root.Model;

    public IReadOnlyList<DiagnosticInfo> Problems() =>
        conflict is { IsForAnyKey: true, IsIgnore: false }
            ?
            [
                Report(
                    DiagnosticDescriptors.InvalidMatchedByOrElse,
                    command.Name,
                    $"'else {(conflict.IsKeep ? "keep" : "update")}' needs 'matched by' to name the key; only 'else discard' goes without it"
                ),
            ]
            : OfReadableClause();

    private List<DiagnosticInfo> OfReadableClause() =>
        [
            .. RowName(),
            .. Target(),
            .. MissingKeyValues(),
            .. PositionLeftOut(),
            .. MissingKeyOfItems(),
            .. conflict.Action switch
            {
                ConflictAction.Ignore => Ignored(),
                ConflictAction.Keep => Kept(),
                _ => Updated(),
            },
        ];

    // The database calls the row an insert proposed 'excluded'.
    private IEnumerable<DiagnosticInfo> RowName()
    {
        if (conflict.IsUpdate && command.Alias == "excluded")
        {
            yield return Unsupported("an upsert cannot call its row 'excluded'");
        }
    }

    /// <summary>
    /// Whether the target names nothing, which <see cref="Problems"/> leaves unsaid when it is the declaration of the
    /// index that is wrong.
    /// </summary>
    public bool NamesNothing() => Refusal() is not null;

    private IReadOnlyList<DiagnosticInfo> Target() => Refusal()?.Problems ?? [];

    private ConflictTarget.Refused? Refusal() =>
        conflict.IsForAnyKey
            ? null
            : ConflictTarget.Of(command.Name, conflict, root, entities, convention)
                as ConflictTarget.Refused;

    // NULL meets no row, so each call of an 'update … matched by' would insert one more (083), unless two nulls are one
    // value to the 'unique' (101).
    private IEnumerable<DiagnosticInfo> MissingKeyValues()
    {
        var target = ConflictTarget.Of(command.Name, conflict, root, entities, convention);

        return command
            .Assignments.Take(conflict.MatchedByAssignmentCount)
            .Where(x =>
                MayBeMissing(x.Value)
                && !target.MeetsWhenMissing(x.WrittenTarget, root, entities, convention)
            )
            .Select(x =>
                ReportAt(
                    DiagnosticDescriptors.InvalidMatchedByOrElse,
                    x.Value.Location,
                    command.Name,
                    ConflictClause.MissingKeyValue(x.WrittenTarget)
                )
            );
    }

    // What a 'with' binding holds is for WithBindingValidator to tell.
    private bool MayBeMissing(CommandValue value) =>
        value.Kind switch
        {
            CommandValueKind.Null => true,
            CommandValueKind.Parameter => IsMissingParameter(value.Text),
            _ => value.Tree?.YieldsNull == true
                || value.Tree?.Unwrapped switch
                {
                    ParameterExpression x => IsMissingParameter(x.Name),
                    NameExpression x => IsOptionalOfRecord(x),
                    _ => false,
                },
        };

    private bool IsMissingParameter(string name) =>
        command.Parameters.Any(x => x.Name == name && x.MayBeMissing);

    private bool IsOptionalOfRecord(NameExpression name)
    {
        if (
            name.Segments.Count != 2
            || command.Parameters.FirstOrDefault(x => x.Name == name.Segments[0].Text)
                is not { Record: { } record }
        )
        {
            return false;
        }

        var member = entities
            .Record(record, module)
            ?.Model.InOrder()
            .FirstOrDefault(x => x.Name == name.Segments[1].Text);

        return member is { Value.IsNullable: true } or { Reference.IsRequired: false };
    }

    // What the statement looks for twice in a list, and the row that an item meets, it finds by what the insert writes.
    private IEnumerable<DiagnosticInfo> MissingKeyOfItems()
    {
        if (
            command.Rows is null
            || command.LeavesAssignmentsOut
            || conflict.IsForAnyKey
            || conflict.IsIgnore
        )
        {
            yield break;
        }

        var written = command
            .Assignments.Select(x => x.Column)
            .Concat(
                InsertOmissions.Of(command, root, entities, convention).BySchema.Select(x => x.Name)
            )
            .Distinct()
            .ToList();

        var leftOut = ConflictTarget
            .Of(command.Name, conflict, root, entities, convention)
            .SameNulls.FirstOrDefault(x => !written.Any(y => Writes(y, [x.Column!])));

        if (leftOut is not null)
        {
            var member = conflict.Key.First(x => ColumnsOf([x])!.Contains(leftOut.Column!));

            yield return Report(
                DiagnosticDescriptors.ConflictTargetUnreliableInList,
                command.Name,
                $"the insert leaves out '{member}' (write '{command.Alias}.{member} = null' for no value)"
            );
        }
    }

    // The next position of an owner is one that none of its elements has.
    private IEnumerable<DiagnosticInfo> PositionLeftOut()
    {
        // The member may be one that the parser did not take.
        if (command.LeavesAssignmentsOut)
        {
            yield break;
        }

        var leftOut = InsertOmissions
            .Of(command, root, entities, convention)
            .ByPosition.Select(x => x.Position.Member);

        // Without a target every unique key counts, and a row that two inserts compute alike would be left out.
        var targeted = conflict.IsForAnyKey ? MembersOfUniqueKeys() : conflict.Key;

        var computed = targeted.FirstOrDefault(name =>
            leftOut.Any(x =>
                EntityColumns.IsNamedBy(
                    _entity,
                    x,
                    name,
                    r => entities.ColumnsOf(root, r, convention)
                )
            )
        );

        if (computed is not null)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictOverNextPosition,
                command.Name,
                computed
            );
        }
    }

    // Those of every unique index too, which refuse a row whether or not 'matched by' names them.
    private IEnumerable<string> MembersOfUniqueKeys() =>
        UniqueKeys
            .Of(_entity)
            .SelectMany(x => x)
            .Concat(
                _entity
                    .Indexes.Where(x => x.IsUnique)
                    .SelectMany(x => x.Members)
                    .SelectMany(x => x.ReadNames)
            );

    // Without the row there is nothing to tell an optional member that is missing from a row that existed.
    private IEnumerable<DiagnosticInfo> Ignored()
    {
        if (command.Returning?.LoneOptionalMember(_entity) is { } member)
        {
            var clause = conflict.IsUpdate ? "'else update … if …'" : "'else discard'";

            yield return Unsupported(
                $"'returning' of the optional member '{member.Name}' after {clause} could not tell a missing value from a row that existed; return the row or a projection"
            );
        }
    }

    // 'keep' returns the row that exists without changing it (080).
    private IEnumerable<DiagnosticInfo> Kept()
    {
        if (!isBound && (isPreceding || command.Returning is null))
        {
            yield return Report(DiagnosticDescriptors.ConflictKeepWithoutReturning, command.Name);
        }

        if (command.Rows is not null)
        {
            foreach (var problem in UnreliableTargetInList())
            {
                yield return problem;
            }
        }

        if (!command.LeavesAssignmentsOut)
        {
            // FilledMemberValidator already reports '@generated' and single-PK '@default(f())' targets.
            var singleKey = EntityColumns.SingleKey(_entity)?.Name;

            var computedDefault = InsertOmissions
                .Of(command, root, entities, convention)
                .BySchema.Where(x => x.Default?.Call is not null && x.Name != singleKey)
                .Select(x => x.Name)
                .FirstOrDefault(conflict.Key.Contains);

            if (computedDefault is not null)
            {
                yield return Unsupported(
                    $"'else keep' cannot target member '{computedDefault}' whose default calls a function unless it is assigned"
                );
            }
        }
    }

    private IEnumerable<DiagnosticInfo> Updated()
    {
        if (
            conflict.Assignments.Count == 0
            && !conflict.LeavesAssignmentsOut
            && (!conflict.CopiesAssignments || !command.LeavesAssignmentsOut)
        )
        {
            yield return Report(DiagnosticDescriptors.NothingAssigned, command.Name, "update");
        }

        if (conflict.IsFromUpdate && !conflict.CopiesAssignments && !conflict.HasBlock)
        {
            yield return Report(DiagnosticDescriptors.NothingAssigned, command.Name, "insert");
        }

        if (conflict.MayDiscard)
        {
            foreach (var problem in Ignored())
            {
                yield return problem;
            }
        }

        if (conflict.KeepsRefusedRow)
        {
            foreach (var problem in Kept())
            {
                yield return problem;
            }
        }
        else if (command.Rows is not null && command.OrderByItem is not null)
        {
            foreach (var problem in UnreliableTargetInList())
            {
                yield return problem;
            }
        }

        var assigned = conflict.Assignments.Select(x => x.Column).ToList();
        var primaryKey = PrimaryKeyColumns();

        // A target that names no member has no columns, and is refused as no key.
        var target = ColumnsOf(conflict.Key);

        foreach (var group in conflict.Assignments.GroupBy(x => x.Column))
        {
            var member = group.Key;
            var first = group.First();

            if (target is not null && Writes(member, target))
            {
                yield return ReportAt(
                    DiagnosticDescriptors.ConflictKeyAssigned,
                    first.ColumnLocation ?? first.Location,
                    command.Name,
                    member
                );
            }
            else if (
                primaryKey.Count > 0
                && Writes(member, primaryKey)
                && first.Overwrite is null
                && !IsFilledByOthers(member)
            )
            {
                yield return ReportAt(
                    DiagnosticDescriptors.PrimaryKeyAssignedInElseUpdate,
                    first.ColumnLocation ?? first.Location,
                    command.Name,
                    member
                );
            }
        }

        foreach (
            var repeated in conflict
                .Assignments.GroupBy(x => x.WrittenTarget, System.StringComparer.Ordinal)
                .Where(x => x.Count() > 1)
        )
        {
            yield return Report(
                DiagnosticDescriptors.DuplicateAssignment,
                command.Name,
                repeated.Key
            );
        }

        if (!conflict.LeavesAssignmentsOut)
        {
            foreach (
                var problem in AssignmentListValidator.ReferencePartProblems(
                    conflict.Assignments,
                    command.Alias,
                    root,
                    entities,
                    convention
                )
            )
            {
                yield return problem;
            }
        }
    }

    private HashSet<string> PrimaryKeyColumns() =>
        new(
            entities.KeyOf(root, convention).Columns.Select(x => x.Column),
            System.StringComparer.Ordinal
        );

    // A partial index or an optional member in the target may not conflict, so a join by the target cannot match it (080).
    private IEnumerable<DiagnosticInfo> UnreliableTargetInList()
    {
        var resolved = ConflictTarget.Of(command.Name, conflict, root, entities, convention);

        if (resolved is ConflictTarget.Refused)
        {
            yield break;
        }

        if (resolved is ConflictTarget.PartialIndex)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictTargetUnreliableInList,
                command.Name,
                "the 'matched by' target is a partial unique index"
            );

            yield break;
        }

        // Two items without the member meet one row there, as two with one value do.
        if (resolved is ConflictTarget.WholeIndex)
        {
            yield break;
        }

        var optional = conflict.Key.FirstOrDefault(IsOptional);

        if (optional is not null)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictTargetUnreliableInList,
                command.Name,
                $"'{optional}' of 'matched by' is optional"
            );
        }
    }

    private bool IsFilledByOthers(string member) =>
        _entity.Properties.FirstOrDefault(x => x.Name == member) is { IsFilledByOthers: true };

    private bool IsOptional(string member) =>
        _entity.Properties.FirstOrDefault(x => x.Name == member) is { IsNullable: true }
        || EntityColumns.ToOne(_entity).FirstOrDefault(x => x.Name == member)
            is { IsRequired: false };

    private HashSet<string>? ColumnsOf(IEnumerable<string> members)
    {
        var columnsByMember = EntityColumns.ColumnsByMember(
            _entity,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        return UniqueKeys.Columns(
            members,
            x => columnsByMember.TryGetValue(x, out var columns) ? columns : null
        );
    }

    // A reference writes the columns of its own: one that it shares is written by the member that holds it.
    private bool Writes(string member, HashSet<string> columns) =>
        EntityColumns.ToOne(_entity).FirstOrDefault(x => x.Name == member) is { } reference
            ? entities
                .ColumnsOf(root, reference, convention)
                .Own()
                .Any(x => columns.Contains(x.Column))
            : ColumnsOf([member]) is { } written && written.Overlaps(columns);

    private DiagnosticInfo Unsupported(string reason) =>
        Report(DiagnosticDescriptors.UnsupportedUpsert, $"Mutation '{command.Name}': {reason}");

    private DiagnosticInfo Report(DiagnosticDescriptor descriptor, params string[] args) =>
        ReportAt(descriptor, conflict.Location, args);

    private static DiagnosticInfo ReportAt(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
