using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>What an entity that moves to another module reads of the session from there (123).</summary>
internal static class SessionsInModule
{
    /// <summary>
    /// The entity as the module <paramref name="to"/> writes it. <c>session.name</c> is then a value of that module, as it always
    /// was after a move; where the module declares none of that name, it stays the value of the module the entity comes from.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="from">The module that it leaves.</param>
    /// <param name="to">The module that it comes to.</param>
    /// <param name="seen">The session values as the second module reads them.</param>
    public static EntityModel Of(
        EntityModel entity,
        string from,
        string to,
        IReadOnlyList<SessionValueModel> seen
    ) => from == to ? entity : SessionsOfEntity.Renamed(entity, x => Of(x, from, to, seen));

    private static SessionName Of(
        SessionName value,
        string from,
        string to,
        IReadOnlyList<SessionValueModel> seen
    )
    {
        var isOfTheModuleLeft =
            value.Module is null
            && seen.Named(value) is null
            && seen.Named(value.Of(from)) is not null;

        return isOfTheModuleLeft ? value.Of(from) : value.SeenFrom(to);
    }
}
