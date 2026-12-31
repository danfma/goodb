using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The warning of a reference that comes back, with the query of each database of the project that lists the rows that
/// refer to one that is gone.
/// </summary>
internal static class OrphanQuery
{
    /// <param name="child">The entity of the reference.</param>
    /// <param name="member">The reference.</param>
    /// <param name="parent">The entity that it refers to, which has a key.</param>
    /// <param name="convention">The naming convention.</param>
    public static IReadOnlyList<string> WarningOf(
        EntityShape child,
        MemberShape member,
        EntityShape parent,
        NamingConvention convention
    )
    {
        var reference = child.Model.References.First(x => x.Name == member.Name);

        // Each column of the reference, with the column of the key that it holds.
        var pairs =
            member.Parts.Count == 0 && member.KeyParts.Count == 0 && member.Column is { } column
                ? [(Column: column, Referenced: parent.Member(parent.Key[0])!.Column!)]
                : child
                    .Targets.ColumnsOf(child.Model, reference, convention)
                    .Select(x => (x.Column, x.Referenced))
                    .ToList();

        var named = string.Join(", ", pairs.Select(x => $"\"{x.Column}\""));

        var onPostgreSql = child.Database.IsSqliteAlone()
            ? Array.Empty<string>()
            : new[]
            {
                "PostgreSQL: " + Query(PostgreSqlRenderer.Instance, child.Table, parent.Table),
            };

        var onSqlite = child.SqliteTable is null
            ? Array.Empty<string>()
            : new[] { "SQLite:     " + Query(SqliteRenderer.Instance, child.Table, parent.Table) };

        return
        [
            $"The foreign key of {named} comes back: rows may refer to a {parent.Name} that is gone. "
                + "Find them with",
            .. onPostgreSql,
            .. onSqlite,
        ];

        string Query(ISqlDialectRenderer renderer, TableRef from, TableRef to)
        {
            var on = pairs.Select(x =>
                $"parent.{renderer.Quote(x.Referenced)} = child.{renderer.Quote(x.Column)}"
            );

            var present = pairs.Select(x => $"child.{renderer.Quote(x.Column)} IS NOT NULL");

            return $"SELECT child.* FROM {renderer.QualifyTable(from)} AS child LEFT JOIN {renderer.QualifyTable(to)} "
                + $"AS parent ON {string.Join(" AND ", on)} WHERE {string.Join(" AND ", present)} "
                + $"AND parent.{renderer.Quote(pairs[0].Referenced)} IS NULL;";
        }
    }
}
