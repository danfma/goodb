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
    string module,
    EntityCatalog entities,
    NamingConvention convention
)
{
    private readonly EntityModel _entity = root.Model;

    private readonly ReturnedMembers? _planned = ReturnedMembers.Of(
        command,
        root,
        module,
        entities,
        convention
    );

    /// <summary>The members that it names, and the names of the record a projection declares.</summary>
    public IReadOnlyList<DiagnosticInfo> Problems()
    {
        if (command.Returning is not { } returning)
        {
            return [];
        }

        var columns = new HashSet<string>(
            _entity.Properties.Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var unknown = returning
            .Members.Where(x =>
                !columns.Contains(x.Name) && !ReturnedMembers.IsPlanned(x, root, entities)
            )
            .Select(NoMember)
            .ToList();

        // A name that is none is told once, and not again by what reads the members as values.
        var unread = unknown.Count == 0 ? _planned?.Problems() ?? [] : [];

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

        return
        [
            .. unknown,
            .. TakenForMembers(returning),
            .. unread,
            .. missingKey,
            .. ClashesOfTheRecord(returning),
        ];
    }

    private IEnumerable<DiagnosticInfo> TakenForMembers(ReturningShape returning) =>
        returning
            .Members.Where(x => !x.IsNamed)
            .Select(x => ParameterForMember.Of(x.Value, root, command.Alias, entities))
            .OfType<DiagnosticInfo>();

    /// <summary>
    /// ORM150 where no row and a missing value would be one answer. Of the last command of a mutation alone: the value of
    /// a binding is needed, so no row there is a failure and not null.
    /// </summary>
    public DiagnosticInfo? Untellable() =>
        command.Kind != CommandKind.Insert
        && command.One is not null
        && ReturnedMembers.LoneOptional(command, root, module, entities, convention) is { } member
            ? LoneOptionalMember.At(
                member.Location,
                $"Mutation '{command.Name}'",
                "returning one",
                member.ValueOf(command.Alias),
                member.WrittenOf(command.Alias)
            )
            : null;

    private DiagnosticInfo NoMember(SelectedMember member) =>
        _entity.References.Any(x => x.Name == member.Name)
            ? new DiagnosticInfo(
                DiagnosticDescriptors.InvalidOperand,
                member.Location!,
                new EquatableArray<string>([
                    $"'{member.ValueOf(command.Alias)}' is a collection, whose items are other rows than the one that 'returning' gives; read it in a query",
                ])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.UnknownQueryColumn,
                member.Location!,
                new EquatableArray<string>([command.Name, member.Name, _entity.Name])
            );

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

        return GeneratedName.Check(
            type,
            returning.Members.Select(x => SelectedMembers.Returned(x, _entity.Name, command.Alias))
        );
    }
}
