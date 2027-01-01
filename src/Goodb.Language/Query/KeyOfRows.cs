using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What no two rows of an entity share, in the terms in which the conditions of a unit are translated (114).</summary>
/// <param name="Parts">What is compared, over the columns of the row, which have no alias.</param>
internal sealed record KeyOfRows(IReadOnlyList<SqlExpr> Parts)
{
    /// <summary>The conditions of the rows that it holds for, all of which apply; none for a key of every row.</summary>
    public IReadOnlyList<SqlExpr> Conditions { get; init; } = [];

    /// <summary>Whether two rows that lack a part are the same for that part (101).</summary>
    public bool HasSameNulls { get; init; }

    /// <summary>
    /// The keys of an entity: those that <see cref="UniqueKeys"/> knows, and its unique indexes, over calls and computed
    /// members too. One that not every database of the project has is none.
    /// </summary>
    public static IReadOnlyList<KeyOfRows> Of(
        CatalogEntity entity,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        // A key over a member that the table keeps (116) is over its column, as what compares the member is.
        var model = entity.Model.WithKeptColumns();

        // A materialized view has a unique index at the most, which its last refresh may have been without.
        if (model.IsView)
        {
            return [];
        }

        var columns = EntityColumns.ColumnsByMember(
            model,
            x => entities.ColumnsOf(entity, x, convention),
            convention
        );

        var members = EntityColumns.ConstraintMembers(
            model,
            x => entities.ColumnsOf(entity, x, convention)
        );

        // What is wrong with an index is said where it is declared.
        var scope = new IndexExpressionScope(
            model.Name,
            members,
            new DeclaredFunctions(entity.Module, entities.Functions.Find),
            convention,
            []
        );

        var translator = new PredicateTranslator(scope);

        var ofMembers = UniqueKeys.Of(model).Select(x => OfColumns(x, columns));

        var ofIndexes = model
            .Indexes.Where(x =>
                x is { IsUnique: true, Sql: null }
                && (!x.IsPostgreSqlOnly || entities.Database.IsPostgreSqlAlone())
            )
            .Select(x => OfIndex(x, columns, translator));

        return [.. ofMembers.Concat(ofIndexes).OfType<KeyOfRows>()];
    }

    private static KeyOfRows? OfColumns(
        IReadOnlyList<string> names,
        Dictionary<string, IReadOnlyList<string>> columns
    ) =>
        UniqueKeys.Columns(names, x => columns.TryGetValue(x, out var held) ? held : null)
            is { Count: > 0 } held
            ? new KeyOfRows([.. held.Select(ColumnOf)])
            : null;

    private static KeyOfRows? OfIndex(
        IndexModel index,
        Dictionary<string, IReadOnlyList<string>> columns,
        PredicateTranslator translator
    )
    {
        var parts = new List<SqlExpr>();

        foreach (var member in index.Members)
        {
            if (!member.IsExpression)
            {
                if (!columns.TryGetValue(member.Name, out var held) || held.Count == 0)
                {
                    return null;
                }

                parts.AddRange(held.Select(ColumnOf));

                continue;
            }

            var written = member.Call ?? member.Computed!.Expression;

            if (written is null || translator.Read(written) is not { } computed)
            {
                return null;
            }

            parts.Add(computed.Sql);
        }

        var conditions = index.Where is { } where ? translator.Condition(where) : null;

        if (index.Where is not null && conditions is null)
        {
            return null;
        }

        return new KeyOfRows(parts)
        {
            Conditions = conditions is null ? [] : [.. Conjuncts(conditions)],
            HasSameNulls = index.AreNullsSame,
        };
    }

    /// <summary>The conditions that <c>&amp;&amp;</c> joins, without the parentheses around them.</summary>
    public static IEnumerable<SqlExpr> Conjuncts(SqlExpr condition) =>
        condition switch
        {
            GroupExpr x => Conjuncts(x.Inner),
            LogicalExpr { Operator: LogicalOperator.And } x => Conjuncts(x.Left)
                .Concat(Conjuncts(x.Right)),
            _ => [condition],
        };

    private static SqlExpr ColumnOf(string column) =>
        new ColumnExpr(null, column, StoredType.Plain(GoodbType.String));
}
