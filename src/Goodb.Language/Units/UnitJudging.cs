using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Units;

/// <summary>What a query and a mutation have alike before their rules are asked.</summary>
/// <param name="Name">The authored name of the unit.</param>
/// <param name="Entity">The entity it is about, as written.</param>
/// <param name="EntityLocation">Where that entity is named.</param>
/// <param name="Unfinished">What the parser could not take of it.</param>
/// <param name="IsWhole">Whether what the parser took of its statements is all that they write.</param>
internal sealed record UnitSubject(
    string Name,
    string Entity,
    LocationInfo EntityLocation,
    UnfinishedParts Unfinished,
    bool IsWhole
);

/// <summary>What the rules say of the units of one file and of one kind.</summary>
/// <param name="Passed">What was planned of those that passed, in the order declared.</param>
/// <param name="Diagnostics">What is wrong with the others.</param>
/// <param name="OfWithheldTypes">
/// What was planned of those that passed and name a type that is not generated, so that no method is written for them.
/// </param>
/// <param name="ReachesLackingEntity">Whether one reaches an entity that lacks members (035).</param>
internal sealed record UnitVerdicts<TPlan>(
    IReadOnlyList<TPlan> Passed,
    IReadOnlyList<TPlan> OfWithheldTypes,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    bool ReachesLackingEntity
);

/// <summary>
/// The start and the end of judging a unit: it needs a name and an entity, and nothing is said of one that reaches an
/// entity that lacks members, nor of what only follows from its not being finished.
/// </summary>
internal static class UnitJudging
{
    /// <param name="units">The units of one file.</param>
    /// <param name="module">The module of the file.</param>
    /// <param name="entities">The entities as the units of the file see them.</param>
    /// <param name="subjectOf">What a unit is about.</param>
    /// <param name="plan">
    /// Holds a unit whose entity was found to its rules; returns its plan, or null after reporting why there is none.
    /// </param>
    /// <param name="cancellationToken">Looked at before each unit.</param>
    public static UnitVerdicts<TPlan> Judge<TUnit, TPlan>(
        IEnumerable<TUnit> units,
        string module,
        EntityCatalog entities,
        Func<TUnit, UnitSubject> subjectOf,
        Func<TUnit, CatalogEntity, List<DiagnosticInfo>, TPlan?> plan,
        CancellationToken cancellationToken
    )
        where TPlan : class =>
        JudgeEach(
            units,
            entities,
            subjectOf,
            (unit, found) =>
            {
                var subject = subjectOf(unit);

                if (entities.Find(subject.Entity, module) is { } root)
                {
                    return plan(unit, root, found);
                }

                found.Add(
                    entities.Unresolved(subject.Name, subject.Entity, subject.EntityLocation)
                );

                return null;
            },
            cancellationToken
        );

    /// <summary><see cref="Judge"/> of units that are about no entity of their own.</summary>
    public static UnitVerdicts<TPlan> JudgeEach<TUnit, TPlan>(
        IEnumerable<TUnit> units,
        EntityCatalog entities,
        Func<TUnit, UnitSubject> subjectOf,
        Func<TUnit, List<DiagnosticInfo>, TPlan?> plan,
        CancellationToken cancellationToken
    )
        where TPlan : class
    {
        var diagnostics = new List<DiagnosticInfo>();
        var passed = new List<TPlan>();
        var ofWithheldTypes = new List<TPlan>();
        var reachesLackingEntity = false;

        foreach (var unit in units)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var subject = subjectOf(unit);

            // Its name is reported with the names of the other units; there is no method to write for it.
            if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(subject.Name)))
            {
                continue;
            }

            var reachedBefore = entities.LackingEntitiesReached;
            var namedBefore = entities.RefusedReferencesNamed;
            var withheldBefore = entities.WithheldTypesReached;
            var found = new List<DiagnosticInfo>();
            var planned = plan(unit, found);

            // The alias is reported where it is declared, and nothing that follows from it is (035).
            if (entities.LackingEntitiesReached > reachedBefore)
            {
                reachesLackingEntity = true;
                continue;
            }

            // The reference is reported where it is declared; the other units of the file do not depend on it.
            if (entities.RefusedReferencesNamed > namedBefore)
            {
                continue;
            }

            diagnostics.AddRange(
                WithoutWhatFollows(found, subject.Unfinished)
                    .Where(x => !subject.Unfinished.Explains(x) && !IsOfNoUse(x, entities.Database))
            );

            // What is wrong with such a unit is said, but its method would name types that nothing generates (#240).
            var reachesWithheldType = entities.WithheldTypesReached > withheldBefore;

            if (planned is not null && subject.IsWhole && subject.Unfinished.IsNothing)
            {
                (reachesWithheldType ? ofWithheldTypes : passed).Add(planned);
            }
        }

        return new UnitVerdicts<TPlan>(passed, ofWithheldTypes, diagnostics, reachesLackingEntity);
    }

    // A form that was removed (105) is told alone, once: what else the rules say of the unit is of what it is read as.
    private static IEnumerable<DiagnosticInfo> WithoutWhatFollows(
        List<DiagnosticInfo> found,
        UnfinishedParts unfinished
    ) =>
        unfinished.HasRemovedForms || found.Any(IsRemovedForm)
            ? found.Where(IsRemovedForm).Distinct()
            : found;

    private static bool IsRemovedForm(DiagnosticInfo problem) =>
        problem.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax;

    // A warning about SQLite, which a project that runs on PostgreSQL alone has no use for (077).
    private static bool IsOfNoUse(DiagnosticInfo problem, TargetDatabase database) =>
        database.IsPostgreSqlAlone() && problem.Descriptor == DiagnosticDescriptors.AsciiOnlyCase;
}
