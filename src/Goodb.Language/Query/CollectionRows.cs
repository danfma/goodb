using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows of a collection, planned up to what they are read as.</summary>
/// <param name="Outer">The names that were in scope around it.</param>
/// <param name="Site">The names where the collection is used, which a search argument is read among.</param>
/// <param name="Query">The query in parentheses, or null for a collection named by its path.</param>
/// <param name="Stages">Its clauses.</param>
/// <param name="Table">The source of its rows.</param>
/// <param name="Entity">What a row is of.</param>
/// <param name="Name">The name of a row.</param>
/// <param name="Alias">The alias of the source in the statement.</param>
internal sealed record CollectionRows(
    (VisibleNames Names, HashSet<string> TakenAliases) Outer,
    VisibleNames Site,
    QueryBlockModel? Query,
    QueryStages Stages,
    TableSource Table,
    CatalogEntity Entity,
    string Name,
    string Alias
)
{
    private readonly bool? _readsValues;

    public bool IsDistinct => Query is { HasSelect: true, Select.Distinct: true };

    /// <summary>Whether they are the values of a collection that an entity holds (047).</summary>
    public bool ReadsValues
    {
        get => _readsValues ?? Name[0] == ReadValuesQuery.Hidden;
        init => _readsValues = value;
    }
}

/// <summary>A collection of a row: the elements that refer to it.</summary>
/// <param name="Entity">What an element is of.</param>
/// <param name="Reference">The collection.</param>
/// <param name="Backlink">The reference of an element to its owner.</param>
/// <param name="OwnerAlias">The alias of the row of the owner.</param>
/// <param name="Columns">The columns of the backlink of an element, each with the column of the owner that it holds.</param>
internal sealed record OwnedCollection(
    CatalogEntity Entity,
    ReferenceModel Reference,
    ReferenceModel Backlink,
    string OwnerAlias,
    IReadOnlyList<ReferenceColumn> Columns
)
{
    /// <summary>What ties an element, under <paramref name="alias"/>, to its owner.</summary>
    public SqlExpr Correlation(string alias) =>
        KeyMatch.Equal(
            Columns.Select(x =>
                (
                    (SqlExpr)new ColumnExpr(alias, x.Column, x.Stored),
                    (SqlExpr)new ColumnExpr(OwnerAlias, x.Referenced, x.Stored),
                    x.Stored.Value
                )
            )
        );
}
