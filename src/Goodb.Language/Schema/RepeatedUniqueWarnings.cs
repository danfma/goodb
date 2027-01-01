using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// A <c>unique</c> beside one with <c>distinct_nulls: false</c> that holds all that it does (#373): <c>matched by</c> names
/// the first, and what a missing value meets then depends on the database.
/// </summary>
internal static class RepeatedUniqueWarnings
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    ) =>
        // PostgreSQL meets the row by either of them.
        database.IsPostgreSqlAlone()
            ? []
            // Each entity of the file that inherits a pair finds it again, and it reads the same there.
            : entities
                // Nothing is written to a view, so no 'matched by' names a key of it.
                .Where(x => !x.IsView && x.UniqueIndexesOverMembers.Any(y => y.AreNullsSame))
                .SelectMany(x => Of(DeclaredUnique.Of(x, targets, convention, database)))
                .Distinct();

    private static IEnumerable<DiagnosticInfo> Of(IReadOnlyList<DeclaredUnique> declared) =>
        declared
            .Where(x => x.AreNullsSame)
            .SelectMany(
                _ => declared.Where(x => !x.AreNullsSame),
                (same, apart) => (Same: same, Apart: apart)
            )
            .Where(x => x.Same.HoldsWhatIsHeldBy(x.Apart))
            .Select(x => Warning(x.Apart, x.Same));

    // Of the two alone, and never of the entity that has them: another that inherits both has to be told the same.
    private static DiagnosticInfo Warning(DeclaredUnique apart, DeclaredUnique same) =>
        new(
            DiagnosticDescriptors.UniqueWithAndWithoutSameNulls,
            apart.Location,
            new EquatableArray<string>([
                RuleNaming.Quoted(apart.IsNamedAsRule, "unique"),
                string.Join(", ", apart.Names.Select(x => $"'{x}'")),
                $"{same.Location.FilePath}({same.Location.LineSpan.Start.Line + 1})",
            ])
        );
}
