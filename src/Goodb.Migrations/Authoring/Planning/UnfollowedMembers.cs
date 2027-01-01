using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The references that stay while the key of an external entity takes another type, which the replay of a first plan shows
/// (<see cref="UnfollowedColumns"/>). Their columns are of the project, and the SQL of a <c>declare</c> changes them.
/// </summary>
internal sealed class UnfollowedMembers
{
    private readonly IReadOnlyList<(QualifiedEntityName Entity, RetypedColumn Column)> _columns;

    private UnfollowedMembers(
        IReadOnlyList<(QualifiedEntityName Entity, RetypedColumn Column)> columns
    ) => _columns = columns;

    public static UnfollowedMembers None { get; } = new([]);

    /// <param name="columns">The columns of the replay.</param>
    /// <param name="after">The state that it ends with.</param>
    public static UnfollowedMembers Of(IReadOnlyList<RetypedColumn> columns, SchemaState after) =>
        new([
            .. from column in columns
            join identity in after.Identities on column.Table.EntityId equals identity.Id
            select (QualifiedEntityName.From(identity.Module, identity.Entity), column),
        ]);

    public bool IsEmpty => _columns.Count == 0;

    public bool AreInTheKeyOf(EntityPair pair) => DeclaredOf(pair).Any(pair.Source.Key.Contains);

    /// <summary>Those of the entity that a <c>declare</c> restates.</summary>
    public IEnumerable<string> DeclaredOf(EntityPair pair) =>
        from x in _columns
        let member = x.Column.Pair.After.Member
        where
            x.Entity == pair.QualifiedName
            && IsOfTheEntity(x.Column.Table)
            && pair.Source.Member(member) is { IsReference: true }
            && pair.Target.Member(member) is { IsReference: true }
        select member;

    /// <summary>The columns that no <c>declare</c> says, as those of an entity whose changes wait.</summary>
    /// <param name="writable">The entities whose changes are written now.</param>
    /// <param name="target">The databases of the project.</param>
    /// <returns>The lines of them, by the module that they are of.</returns>
    public IEnumerable<(string Module, IReadOnlyList<string> Lines)> LeftBy(
        IReadOnlyList<EntityPair> writable,
        TargetDatabase target
    )
    {
        var declared = writable
            .SelectMany(DeclaredOf, (pair, member) => (pair.QualifiedName, member))
            .ToHashSet();

        // The table of a collection has the key of its entity.
        return _columns
            .Where(x =>
                IsOfTheEntity(x.Column.Table)
                    ? !declared.Contains((x.Entity, x.Column.Pair.After.Member))
                    : declared.All(y => y.QualifiedName != x.Entity)
            )
            .GroupBy(x => x.Entity.Module)
            .Select(x => (x.Key, RetypedColumns.LinesOf([.. x.Select(y => y.Column)], target)));
    }

    private static bool IsOfTheEntity(PhysicalTable table) => table.Id == table.EntityId;
}
