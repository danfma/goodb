using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>What an entity reads of the session (041).</summary>
internal static class SessionReads
{
    /// <summary>The values that the condition of a policy reads, as it names them.</summary>
    public static IEnumerable<SessionName> Of(PolicyModel policy) =>
        policy.Condition.DescendantsAndSelf().OfType<SessionExpression>().Select(x => x.Value);

    /// <summary>The values that a policy or a default of the entity reads, as it names them.</summary>
    public static IEnumerable<SessionName> Of(EntityModel entity) =>
        entity
            .Properties.Select(x => x.Default?.Session)
            .OfType<SessionName>()
            .Concat(entity.Policies.SelectMany(Of));

    /// <summary>Whether an entity of <paramref name="module"/> reads the value, which names the module that declares it.</summary>
    public static bool Reads(this EntityModel entity, string module, SessionName value) =>
        Of(entity).Any(x => x.Of(module) == value);

    /// <summary>
    /// The modules whose values the policies of the table of an entity read (123): that of the entity first, and the others in
    /// the order of their names. The table of a collection is held by the policies of its owner (048).
    /// </summary>
    public static IReadOnlyList<string> ModulesReadByPolicies(EntityModel entity, string module) =>
        [
            .. entity
                .Policies.Concat(entity.OwnerPolicies)
                .SelectMany(Of)
                .Select(x => x.Module ?? module)
                .Distinct()
                .OrderBy(x => x == module ? 0 : 1)
                .ThenBy(x => x, System.StringComparer.Ordinal),
        ];
}
