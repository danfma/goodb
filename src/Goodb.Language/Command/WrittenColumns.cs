using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The columns that the members of an entity write, by which a member is known to be of a key that does not name it: a
/// composite reference gives the columns of several members (040).
/// </summary>
internal sealed class WrittenColumns(
    CatalogEntity root,
    EntityCatalog entities,
    NamingConvention convention
)
{
    private readonly Lazy<Dictionary<string, IReadOnlyList<string>>> _columnsByMember = new(() =>
        EntityColumns.ColumnsByMember(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            convention
        )
    );

    public HashSet<string> OfPrimaryKey() =>
        new(entities.KeyOf(root, convention).Columns.Select(x => x.Column), StringComparer.Ordinal);

    /// <summary>The columns of <paramref name="members"/>, or null where one of them has none.</summary>
    public HashSet<string>? Of(IEnumerable<string> members) =>
        UniqueKeys.Columns(
            members,
            x => _columnsByMember.Value.TryGetValue(x, out var columns) ? columns : null
        );

    /// <summary>
    /// The columns that no update of a conflict writes (083): those of the primary key, and of the <paramref name="key"/>
    /// that the row was found by.
    /// </summary>
    public HashSet<string> OfKeys(IEnumerable<string> key) =>
        new(OfPrimaryKey().Concat(Of(key) ?? []), StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="member"/> writes one of <paramref name="columns"/>. A reference writes the columns of its
    /// own: one that it shares is written by the member that holds it.
    /// </summary>
    public bool Writes(string member, HashSet<string> columns) =>
        EntityColumns.ToOne(root.Model).FirstOrDefault(x => x.Name == member) is { } reference
            ? entities
                .ColumnsOf(root, reference, convention)
                .Own()
                .Any(x => columns.Contains(x.Column))
            : Of([member]) is { } written && written.Overlaps(columns);
}
