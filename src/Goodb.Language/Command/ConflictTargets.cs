using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What each <c>matched by</c> of one mutation names, looked for once: the rules and the plan read the same answer.
/// </summary>
internal sealed class ConflictTargets(
    string mutation,
    EntityCatalog entities,
    NamingConvention convention
)
{
    // By the clause itself: what a mutation is copied with on its way to the plan keeps it.
    private readonly List<(ConflictClause Clause, ConflictTarget Target)> _found = [];

    /// <summary>What <paramref name="clause"/> names of the keys of <paramref name="root"/>.</summary>
    public ConflictTarget Of(ConflictClause clause, CatalogEntity root)
    {
        if (_found.FirstOrDefault(x => ReferenceEquals(x.Clause, clause)).Target is { } known)
        {
            return known;
        }

        var target = ConflictTarget.Of(mutation, clause, root, entities, convention);
        _found.Add((clause, target));

        return target;
    }

    /// <summary>The same for a clause that passed its rules, which refuse one that names nothing.</summary>
    public ConflictTarget Accepted(ConflictClause clause, CatalogEntity root) =>
        Of(clause, root) switch
        {
            ConflictTarget.Refused => throw new InvalidOperationException(
                $"Mutation '{mutation}' reached its statement with a conflict target that names nothing."
            ),
            var target => target,
        };
}
