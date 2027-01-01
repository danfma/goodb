using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>Checks what <c>returning</c> asks of a command.</summary>
internal sealed class ReturningValidator(
    CommandModel command,
    CatalogEntity root,
    RowMembers computed
)
{
    private readonly EntityModel _entity = root.Model;

    /// <summary>The members that it names, and the names of the record a projection declares.</summary>
    public IReadOnlyList<DiagnosticInfo> Problems()
    {
        if (command.Returning is not { } returning)
        {
            return [];
        }

        if (returning.RefusedValue is { } named)
        {
            return [named.Refusal(KeyAsWritten())];
        }

        var columns = new HashSet<string>(
            _entity.Properties.Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var unknown = returning.Members.Where(x => !columns.Contains(x.Name)).Select(NoMember);

        var missingKey =
            command.OrderByItem is { } orderBy && root.Key is null && !root.HasCompositeKey
                ? new[]
                {
                    new DiagnosticInfo(
                        DiagnosticDescriptors.OrderedInsertWithoutPrimaryKey,
                        orderBy,
                        new EquatableArray<string>([command.Name, _entity.Name])
                    ),
                }
                : [];

        return [.. unknown, .. missingKey, .. ClashesOfTheRecord(returning)];
    }

    /// <summary>
    /// ORM150 where no row and a missing value would be one answer. Of the last command of a mutation alone: the value of
    /// a binding is needed, so no row there is a failure and not null.
    /// </summary>
    public DiagnosticInfo? Untellable() =>
        command.Kind != CommandKind.Insert
        && command is { One: not null, Returning: { } returning }
        && returning.LoneOptionalMember(_entity) is { } member
            ? new DiagnosticInfo(
                DiagnosticDescriptors.ReturningCannotTellNoRow,
                member.Location,
                new EquatableArray<string>([
                    $"Mutation '{command.Name}'",
                    "returning one",
                    $"{command.Alias}.{member.Name}",
                ])
            )
            : null;

    private DiagnosticInfo NoMember(SelectedMember member) =>
        computed.Find(root, member.Name) is { } found
            ? new DiagnosticInfo(
                DiagnosticDescriptors.FunctionNotCalledHere,
                member.Location!,
                new EquatableArray<string>([
                    found.Function.Name,
                    "a 'returning'",
                    ReasonsOfNoCall.ReturningTakesWhatIsHeld,
                ])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.UnknownQueryColumn,
                member.Location!,
                new EquatableArray<string>([command.Name, member.Name, _entity.Name])
            );

    // The members of the key that 'returning' takes, or the first member where it takes none of them.
    private string? KeyAsWritten()
    {
        var names = _entity.Properties.Select(x => x.Name).ToList();
        var key = EntityColumns.KeyNames(_entity).Where(names.Contains).ToList();
        var shown = key.Count > 0 ? key : names.Take(1).ToList();

        return shown.Count == 0
            ? null
            : "{ " + string.Join("; ", shown.Select(x => $"{command.Alias}.{x}")) + " }";
    }

    private IEnumerable<DiagnosticInfo> ClashesOfTheRecord(ReturningShape returning)
    {
        if (returning.Kind != ReturningKind.Projection)
        {
            return [];
        }

        var type = new GeneratedType(
            command.ResultTypeName,
            $"a result member of mutation '{command.Name}'"
        );

        return GeneratedName.Check(type, returning.Members.Select(SelectedMembers.Returned));
    }
}
