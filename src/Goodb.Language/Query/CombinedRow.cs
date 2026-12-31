using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What selects a whole row of several queries (098), which has members and no class of its own.</summary>
internal static class CombinedRow
{
    /// <summary>The row that has <paramref name="members"/>, as an entity of no table.</summary>
    public static CatalogEntity Of(
        string alias,
        IEnumerable<PropertyModel> members,
        string module
    ) =>
        new(
            new EntityModel(
                alias,
                new EquatableArray<PropertyModel>([.. members]),
                new EquatableArray<ReferenceModel>([])
            ),
            module,
            string.Empty,
            string.Empty
        )
        {
            IsOfQueries = true,
        };

    /// <summary><paramref name="query"/> with every member named where it selects the row.</summary>
    public static QueryBlockModel WithItsMembers(QueryBlockModel query, EntityModel row) =>
        query.HasSelect && SelectsTheRow(query.Select)
            ? query with
            {
                Select = query.Select with
                {
                    Projection = new EquatableArray<SelectedMember>([
                        .. row.Properties.Select(x => new SelectedMember(x.Name, query.Location)),
                    ]),
                },
            }
            : query;

    /// <summary>What an editor shows as the type of a row: the entity, or the members where it is of several queries.</summary>
    public static string NameOf(CatalogEntity row) =>
        !row.IsOfQueries
            ? row.Model.Name
            : "{ "
                + string.Join(
                    "; ",
                    row.Model.Properties.Select(x =>
                        x.Name + ": " + x.DslType + (x.IsNullable ? "?" : string.Empty)
                    )
                )
                + " }";

    private static bool SelectsTheRow(SelectModel select) =>
        select is { Shape: null, Composition: null, Value: null } && select.Projection.Count == 0;
}
