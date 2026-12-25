using System.Collections.Generic;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The warning of a reference that comes back, with the query of each database that lists the rows that refer to one
/// that is gone.
/// </summary>
internal static class OrphanQuery
{
    /// <param name="child">The entity of the reference.</param>
    /// <param name="member">The reference.</param>
    /// <param name="parent">The entity that it refers to, which has a key of one member.</param>
    public static IReadOnlyList<string> WarningOf(
        EntityShape child,
        MemberShape member,
        EntityShape parent
    )
    {
        var key = parent.Member(parent.Key[0])!.Column;

        return
        [
            $"The foreign key of \"{member.Column}\" comes back: rows may refer to a {parent.Name} that is gone. "
                + "Find them with",
            "PostgreSQL: " + Query(PostgreSqlRenderer.Instance, child.Table, parent.Table),
            "SQLite:     " + Query(SqliteRenderer.Instance, child.Table, parent.Table),
        ];

        string Query(ISqlDialectRenderer renderer, TableRef from, TableRef to)
        {
            var column = renderer.Quote(member.Column);
            var target = renderer.Quote(key);

            return $"SELECT child.* FROM {renderer.QualifyTable(from)} AS child LEFT JOIN {renderer.QualifyTable(to)} "
                + $"AS parent ON parent.{target} = child.{column} WHERE child.{column} IS NOT NULL "
                + $"AND parent.{target} IS NULL;";
        }
    }
}
