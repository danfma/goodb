using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a declaration that entities inherit has wrong, which each of them finds again at the place it is written.
/// </summary>
internal static class InheritedProblems
{
    /// <summary>
    /// The problems that <paramref name="rules"/> finds in the entities, each reason told once at its location. An
    /// abstract entity is judged first, so what it has wrong itself is told of it. Two entities that fail for different
    /// reasons are both told.
    /// </summary>
    /// <param name="entities">The entities to judge.</param>
    /// <param name="rules">
    /// What is wrong with one entity. The name of the entity may change the text of a problem, never which problems are
    /// found or their order; what tells two reasons apart has to be in the text besides that name.
    /// </param>
    public static IEnumerable<DiagnosticInfo> ToldOnce(
        IEnumerable<EntityModel> entities,
        Func<EntityModel, IEnumerable<DiagnosticInfo>> rules
    ) => ToldOnce(entities, rules, x => rules(x with { Name = string.Empty }));

    /// <summary>
    /// The same, for rules that judge the name of the entity, which cannot be taken from it to tell the reasons.
    /// </summary>
    /// <param name="entities">The entities to judge.</param>
    /// <param name="rules">What is wrong with one entity.</param>
    /// <param name="reasons">
    /// The problems of <paramref name="rules"/> in the same order, without what only names the entity.
    /// </param>
    public static IEnumerable<DiagnosticInfo> ToldOnce(
        IEnumerable<EntityModel> entities,
        Func<EntityModel, IEnumerable<DiagnosticInfo>> rules,
        Func<EntityModel, IEnumerable<DiagnosticInfo>> reasons
    ) =>
        entities
            .OrderByDescending(x => x.IsAbstract)
            .SelectMany(x => WithReasons(x, rules, reasons))
            .GroupBy(x => x.Reason)
            .Select(x => x.First().Problem);

    // The reason is the problem as it reads without the name of the entity. The rules run a second time for it, only
    // over an entity that has something wrong, and find the same problems in the same order.
    private static IEnumerable<(DiagnosticInfo Problem, DiagnosticInfo Reason)> WithReasons(
        EntityModel entity,
        Func<EntityModel, IEnumerable<DiagnosticInfo>> rules,
        Func<EntityModel, IEnumerable<DiagnosticInfo>> reasons
    )
    {
        var problems = rules(entity).ToList();

        return problems.Count == 0
            ? []
            : problems.Zip(reasons(entity), (problem, reason) => (problem, reason));
    }
}
