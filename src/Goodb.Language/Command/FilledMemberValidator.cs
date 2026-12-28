using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Checks that a command writes nothing that the database or Goodb fills, unless an insert says <c>overwrite</c>, and
/// that its <c>on conflict</c> can happen (029).
/// </summary>
internal sealed class FilledMemberValidator(
    CommandModel command,
    CatalogEntity root,
    EntityCatalog entities,
    NamingConvention convention
)
{
    private readonly EntityModel _entity = root.Model;

    public IReadOnlyList<DiagnosticInfo> Problems()
    {
        var inserts = command.Kind == CommandKind.Insert;

        var updated = command.Conflict is { } conflict
            ? conflict.Assignments.Where(x => !x.IsCopied)
            : [];

        return
        [
            .. command
                .Assignments.Where(x => !x.IsCopied)
                .SelectMany(x => OfAssignment(x, inserts)),
            .. updated.SelectMany(x => OfAssignment(x, inserts: false)),
            .. OfConflictKey(),
            .. OfConflictOverCalledKey(),
        ];
    }

    private IEnumerable<DiagnosticInfo> OfAssignment(Assignment assignment, bool inserts)
    {
        var member = _entity.Properties.FirstOrDefault(x => x.Name == assignment.Column);
        var filler = member is null ? null : Filler(member);
        var written = $"{command.Alias}.{assignment.Column}";

        if (assignment.Overwrite is { } overwrite)
        {
            if (!inserts)
            {
                yield return Report(
                    DiagnosticDescriptors.MisplacedOverwrite,
                    overwrite,
                    written,
                    "it stands only in an 'insert'"
                );
            }
            else if (filler is null)
            {
                yield return Report(
                    DiagnosticDescriptors.MisplacedOverwrite,
                    overwrite,
                    written,
                    "a plain assignment is enough, as nothing else fills it"
                );
            }
        }
        else if (filler is not null)
        {
            var advice = inserts
                ? $"; to write it in place of that, say 'overwrite {written} = …'"
                : string.Empty;

            yield return Report(
                DiagnosticDescriptors.AssignedFilledMember,
                assignment.Location,
                assignment.Column,
                filler + advice
            );
        }
    }

    // Until the row is inserted it has no such key, so no row can have the same one.
    private IEnumerable<DiagnosticInfo> OfConflictKey()
    {
        // Where an assignment was left out, it may be the one that writes the key.
        if (command.Conflict is not { } conflict || command.LeavesAssignmentsOut)
        {
            yield break;
        }

        var overwritten = command
            .Assignments.Where(x => x.Overwrite is not null)
            .Select(x => x.Column);

        var chosen = ChosenByTheDatabase(_entity, conflict.Key, overwritten);

        if (chosen is not null)
        {
            yield return Report(
                DiagnosticDescriptors.ConflictOverGeneratedKey,
                conflict.Location,
                chosen
            );
        }
    }

    // A function gives the only member of a key another value at each insert (066), so the row that the insert proposes
    // has none that is there. Over a 'unique' it may give one value to several, as the user of the session is.
    private IEnumerable<DiagnosticInfo> OfConflictOverCalledKey()
    {
        if (
            command.Conflict is not { } conflict
            || command.LeavesAssignmentsOut
            || EntityColumns.SingleKey(_entity) is not { Default.Call: { } call } key
            || !conflict.Key.Any(x =>
                EntityColumns.IsNamedBy(
                    _entity,
                    key.Name,
                    x,
                    r => entities.ColumnsOf(root, r, convention)
                )
            )
            || command.Assignments.Any(x => x.Column == key.Name)
        )
        {
            yield break;
        }

        yield return Report(
            DiagnosticDescriptors.ConflictOverCalledKey,
            conflict.Location,
            key.Name,
            call.Written
        );
    }

    // Null for a member that a command may assign, a '@default' one included.
    private static string? Filler(PropertyModel member) =>
        !member.IsFilledByOthers ? null
        : member.Fill == MemberFill.Database ? "the database fills it at the insert"
        : "Goodb writes 0 at the insert and adds 1 in every update; a condition may compare it";

    /// <summary>
    /// The member of a conflict key whose value the database chooses at the insert, so that no row can conflict on it.
    /// </summary>
    public static string? ChosenByTheDatabase(
        EntityModel entity,
        IEnumerable<string> key,
        IEnumerable<string> overwritten
    ) =>
        key.Except(overwritten)
            .FirstOrDefault(x => entity.Properties.Any(p => p.Name == x && p.IsGenerated));

    private DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>([command.Name, .. args]));
}
