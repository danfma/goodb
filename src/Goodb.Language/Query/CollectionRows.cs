using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows of a collection, planned up to what they are read as.</summary>
/// <param name="Outer">The names that were in scope around it.</param>
/// <param name="Site">The names where the collection is used, which the body of a lambda is read among.</param>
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
    public bool IsDistinct => Query?.Select.Distinct == true;
}

/// <summary>A collection of a row: the elements that refer to it.</summary>
internal sealed record OwnedCollection(
    CatalogEntity Entity,
    ReferenceModel Reference,
    ReferenceModel Backlink,
    string OwnerAlias,
    PropertyModel OwnerKey
)
{
    /// <summary>What ties an element, under <paramref name="alias"/>, to its owner.</summary>
    public SqlExpr Correlation(string alias, Emit.NamingConvention convention)
    {
        var type = GoodbType.From(OwnerKey.DslType);

        return new ComparisonExpr(
            new ColumnExpr(
                alias,
                Schema.EntityColumns.ForeignKeyColumn(Backlink, convention),
                type
            ),
            ComparisonOperator.Equal,
            new ColumnExpr(
                OwnerAlias,
                Schema.EntityColumns.ValueColumn(OwnerKey, convention),
                type
            ),
            type
        );
    }
}
