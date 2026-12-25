using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The columns of an entity that would be one in the database (FR-057).</summary>
internal static class ColumnCollisions
{
    /// <summary>
    /// Finds column name collisions within an entity under the active convention: two members, a reference's foreign
    /// key among them, resolving to the same database column name, or to names PostgreSQL cuts to one (FR-057).
    /// Reported as ORM013.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Of(EntityModel entity, NamingConvention convention)
    {
        var values = entity.Properties.Select(x =>
            (Member: x.Name, Column: NamingConventions.Resolve(x.Name, x.NameOverride, convention))
        );

        var keys = EntityColumns
            .ToOne(entity)
            .Select(x => (Member: x.Name, Column: EntityColumns.ForeignKeyColumn(x, convention)));

        var seen = new Dictionary<string, string>(System.StringComparer.Ordinal);

        foreach (var (member, column) in values.Concat(keys))
        {
            var kept = ConstraintNames.Kept(column);

            if (seen.TryGetValue(kept, out var firstMember))
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.NameCollision,
                    null,
                    new EquatableArray<string>([entity.Name, firstMember, member, kept])
                );
            }
            else
            {
                seen[kept] = member;
            }
        }
    }
}
