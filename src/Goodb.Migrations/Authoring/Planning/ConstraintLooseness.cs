using System.Globalization;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>Whether a constraint refuses no row that the one before it accepted: then it cannot fail.</summary>
internal static class ConstraintLooseness
{
    public static bool Loosens(ComparedConstraint before, ComparedConstraint after)
    {
        if (
            before.Declaration is not { } old
            || after.Declaration is not { } now
            || old.Kind != now.Kind
            || !before.Members.Equals(after.Members)
        )
        {
            return false;
        }

        return now.Kind switch
        {
            ConstraintKind.Max or ConstraintKind.MaxExclusive or ConstraintKind.MaxLength =>
                AtLeast(now, 0, old, 0),
            ConstraintKind.Min or ConstraintKind.MinExclusive or ConstraintKind.MinLength =>
                AtLeast(old, 0, now, 0),
            ConstraintKind.Range => AtLeast(old, 0, now, 0) && AtLeast(now, 1, old, 1),
            // One length is the least and the most at once.
            ConstraintKind.Length => AtLeast(old, 0, now, 0)
                && AtLeast(now, now.Args.Count - 1, old, old.Args.Count - 1),
            ConstraintKind.OneOf => old.Args.All(x => now.Args.Contains(x)),
            _ => false,
        };
    }

    // Numbers alone are compared: of anything else, such as a date, nothing is taken for granted.
    private static bool AtLeast(
        ConstraintModel greater,
        int greaterAt,
        ConstraintModel lesser,
        int lesserAt
    ) =>
        Number(greater, greaterAt) is { } high
        && Number(lesser, lesserAt) is { } low
        && high >= low;

    private static decimal? Number(ConstraintModel constraint, int at) =>
        at < constraint.Args.Count
        && decimal.TryParse(
            constraint.Args[at].Value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var number
        )
            ? number
            : null;
}
