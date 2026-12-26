using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>What an entity reads of the session (041).</summary>
internal static class SessionReads
{
    /// <summary>Whether a policy or a default of the entity reads that value.</summary>
    public static bool Reads(this EntityModel entity, string value) =>
        entity.Properties.Any(x => x.Default?.Session == value)
        || entity.Policies.Any(x =>
            x.Condition.DescendantsAndSelf().OfType<SessionExpression>().Any(y => y.Name == value)
        );
}
