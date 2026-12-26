using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>Joins the references of a path, once each.</summary>
internal static class JoinPath
{
    /// <summary>
    /// Adds to <paramref name="joins"/> what <paramref name="hops"/> need and returns the alias of the last row.
    /// A join is inner when the reference and those above it are required, which the foreign key guarantees.
    /// </summary>
    public static string Add(
        IReadOnlyList<NavigationHop> hops,
        RowSymbol row,
        List<SqlJoin> joins,
        NamingConvention convention
    )
    {
        var alias = row.SqlAlias;
        var mayBeAbsent = row.IsOptional;

        foreach (var hop in hops)
        {
            mayBeAbsent |= !hop.Reference.IsRequired;

            var target = SourceAlias.Of(
                hop.Reference.Name,
                alias,
                isRoot: row.IsRoot && alias == row.SqlAlias
            );

            if (joins.All(x => x.Target.Alias != target))
            {
                joins.Add(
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
            }

            alias = target;
        }

        return alias;
    }
}
