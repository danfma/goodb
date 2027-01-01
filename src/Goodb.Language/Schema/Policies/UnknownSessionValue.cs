using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>A value that an entity reads of the session and that its module does not declare (041).</summary>
internal static class UnknownSessionValue
{
    /// <param name="entity">The entity that reads it, in a policy or a default, its own or an inherited one.</param>
    /// <param name="name">The name after <c>session.</c>.</param>
    /// <param name="location">Where it is read.</param>
    public static DiagnosticInfo Of(EntityModel entity, string name, LocationInfo location) =>
        new(
            DiagnosticDescriptors.UnknownSessionValue,
            entity.InheritedSessionReads.FirstOrDefault(x => x.Reads.Contains(location))?.ExtendedAt
                ?? location,
            new EquatableArray<string>([name, entity.Module ?? "the schema"])
        );
}
