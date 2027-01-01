using System.Collections.Generic;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>The joins of the references of a path, once each.</summary>
/// <param name="Alias">The alias of the row that the path leads to.</param>
/// <param name="From">The alias of the row that the first of the joins starts at.</param>
/// <param name="Joins">The joins that the path needs.</param>
/// <param name="MayBeAbsent">Whether the path may lead to no row.</param>
internal sealed record JoinPath(
    string Alias,
    string From,
    IReadOnlyList<SqlJoin> Joins,
    bool MayBeAbsent
)
{
    /// <summary>
    /// Builds the joins needed for <paramref name="hops"/> starting from <paramref name="row"/>. A reference that a
    /// <c>join</c> followed leads to the row of that <c>join</c>, which needs none (120).
    /// </summary>
    public static JoinPath Build(
        IReadOnlyList<NavigationHop> hops,
        RowSymbol row,
        UnitScope scope,
        NamingConvention convention
    )
    {
        var alias = row.SqlAlias;
        var from = alias;
        var mayBeAbsent = row.IsOptional;
        var built = new List<SqlJoin>(hops.Count);

        foreach (var hop in hops)
        {
            if (scope.Following(alias, hop.Reference.Name) is { } joined)
            {
                alias = joined.SqlAlias;
                from = alias;
                mayBeAbsent = joined.IsOptional;

                continue;
            }

            mayBeAbsent |= !hop.Reference.IsRequired;

            var target = SourceAlias.Of(
                hop.Reference.Name,
                alias,
                isRoot: row.IsRoot && alias == row.SqlAlias
            );

            built.Add(
                ReferenceJoin.Create(
                    hop.Columns,
                    alias,
                    target,
                    hop.Target,
                    hop.Schema,
                    mayBeAbsent,
                    convention
                )
            );

            alias = target;
        }

        return new JoinPath(alias, from, built, mayBeAbsent);
    }
}
