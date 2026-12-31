using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The columns of the references that do not fit their target between two statements of a migration, as when a shared
/// part changes on both sides (040). Those that such a reference falls back to were never there: it has those that it
/// had where it last fitted, or else those that it takes where it next does, by the member. One that does not fit again
/// is not between two statements.
/// </summary>
/// <param name="earlier">The states before the one that is translated in its migration, the latest first.</param>
/// <param name="later">The states after it, in order.</param>
/// <param name="convention">The naming convention of the migrations.</param>
internal sealed class BorrowedColumns(
    IEnumerable<NearbyState> earlier,
    IEnumerable<NearbyState> later,
    NamingConvention convention
)
{
    // Most states have no reference that waits, and then none of those near them is listed.
    private readonly Lazy<List<NearbyReferences>> _earlier = Listed(earlier, convention);
    private readonly Lazy<List<NearbyReferences>> _later = Listed(later, convention);

    /// <summary>The columns of each reference of the entity that waits to fit its target, by the member.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ReferenceColumn>> Of(EntityReferences written)
    {
        var borrowed = new Dictionary<string, IReadOnlyList<ReferenceColumn>>();

        if (written.Entity.IsKept)
        {
            return borrowed;
        }

        foreach (
            var reference in written.References.Where(x => !written.Fits(x.Member, convention))
        )
        {
            if (FirstFitting(_later.Value, written.Entity.Id, reference) is { } next)
            {
                borrowed[reference.Member.Name] =
                    FirstFitting(_earlier.Value, written.Entity.Id, reference) ?? next;
            }
        }

        return borrowed;
    }

    private static IReadOnlyList<ReferenceColumn>? FirstFitting(
        IEnumerable<NearbyReferences> states,
        int entityId,
        StateReference reference
    ) =>
        states
            .Select(x => x.FittingColumns(entityId, reference))
            .FirstOrDefault(x => x is not null);

    private static Lazy<List<NearbyReferences>> Listed(
        IEnumerable<NearbyState> states,
        NamingConvention convention
    ) => new(() => [.. states.Select(x => new NearbyReferences(x, convention))]);
}
