using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What an entity reads of the session by extending a base of another module (041). The base is right where it is written:
/// the values that it reads are those of the module of the entity, so one that lacks them is told where it is extended.
/// </summary>
/// <param name="ExtendedAt">Where the base is named.</param>
/// <param name="Reads">Where the base reads the session.</param>
internal sealed record InheritedSessionReads(
    LocationInfo ExtendedAt,
    EquatableArray<LocationInfo> Reads
)
{
    /// <summary>What an entity of <paramref name="module"/> takes over with <paramref name="inherited"/>.</summary>
    /// <param name="inherited">The base.</param>
    /// <param name="extendedAt">Where the entity names it.</param>
    /// <param name="module">The module of the entity.</param>
    public static IEnumerable<InheritedSessionReads> Of(
        EntityModel inherited,
        LocationInfo extendedAt,
        string module
    )
    {
        // A base of the same module is told itself, at the place where it extends the other one.
        if (inherited.Module == module)
        {
            return inherited.InheritedSessionReads;
        }

        var reads = inherited
            .Policies.SelectMany(x => x.Condition.DescendantsAndSelf().OfType<SessionExpression>())
            .Select(x => x.Location)
            .Concat(
                inherited
                    .Properties.Where(x => x.Default?.Session is not null)
                    .Select(x => x.Default!.Location)
            )
            .ToList();

        return reads.Count == 0
            ? []
            : [new InheritedSessionReads(extendedAt, new EquatableArray<LocationInfo>([.. reads]))];
    }
}
