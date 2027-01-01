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
            : InheritedProblems.ToldOnce(
                // Nothing is written to a view, so no 'matched by' names a key of it.
                entities.Where(x =>
                    !x.IsView && x.UniqueIndexesOverMembers.Any(y => y.AreNullsSame)
                ),
                x => Of(x, DeclaredUnique.Of(x, targets, convention, database))
            );

    private static IEnumerable<DiagnosticInfo> Of(
        EntityModel entity,
        IReadOnlyList<DeclaredUnique> declared
    ) =>
        declared
            .Where(x => x.AreNullsSame)
            .SelectMany(
                _ => declared.Where(x => !x.AreNullsSame),
                (same, apart) => (Same: same, Apart: apart)
            )
            .Where(x => x.Same.HoldsWhatIsHeldBy(x.Apart))
            .Select(x => Warning(entity, x.Apart, x.Same))
            .Distinct();

    private static DiagnosticInfo Warning(
        EntityModel entity,
        DeclaredUnique apart,
        DeclaredUnique same
    )
    {
        var second = IsSecond(apart, same) ? apart : same;

        // What else inherits the one without the argument would be left with no key.
        var correction =
            apart.IsInherited && !same.IsInherited
                ? "write 'distinct_nulls: false' in the one that is inherited, which others may inherit too, and leave this one out"
                : "leave out the one without 'distinct_nulls: false', as the other holds what it does";

        return new DiagnosticInfo(
            DiagnosticDescriptors.UniqueWithAndWithoutSameNulls,
            second.Location,
            new EquatableArray<string>([
                RuleNaming.Quoted(second.IsNamedAsRule, "unique"),
                entity.Name,
                string.Join(", ", second.Names.Select(x => $"'{x}'")),
                correction,
            ])
        );
    }

    // What the entity declares comes after what it inherits, and the rest is in the order of the text.
    private static bool IsSecond(DeclaredUnique one, DeclaredUnique other) =>
        one.IsInherited != other.IsInherited
            ? other.IsInherited
            : one.Location.FilePath == other.Location.FilePath
                && one.Location.TextSpan.Start > other.Location.TextSpan.Start;
}
