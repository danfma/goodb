using System.Collections.Generic;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>Joins the references of a path, once each.</summary>
internal static class JoinPath
{
    /// <summary>
    /// Builds the joins needed for <paramref name="hops"/> starting from <paramref name="row"/>, along with the alias
    /// of the final joined row.
    /// </summary>
    public static (string Alias, List<SqlJoin> Joins) Build(
        IReadOnlyList<NavigationHop> hops,
        RowSymbol row,
        NamingConvention convention
    )
    {
        var alias = row.SqlAlias;
        var mayBeAbsent = row.IsOptional;
        var built = new List<SqlJoin>(hops.Count);

        foreach (var hop in hops)
        {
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

        return (alias, built);
    }
}
