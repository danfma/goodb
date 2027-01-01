using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The tables of the project on both sides of one step of a migration.</summary>
/// <param name="Before">Those that the step finds.</param>
/// <param name="After">Those that it leaves.</param>
internal sealed record TablesAroundStep(
    IReadOnlyList<PhysicalTable> Before,
    IReadOnlyList<PhysicalTable> After
)
{
    /// <param name="migration">The steps of the migration, in order.</param>
    /// <param name="at">The place of the step among them.</param>
    /// <param name="convention">The naming convention of the project.</param>
    public static TablesAroundStep Of(
        IReadOnlyList<ReplayStep> migration,
        int at,
        NamingConvention convention
    )
    {
        var step = migration[at];

        // A reference that does not fit keeps the columns that it had, so the states before are read too.
        var earlier = migration.Take(at).Select(x => new ReplayUnit(x)).ToList();

        return new TablesAroundStep(
            PhysicalLowering.TablesOf(
                step.Before,
                NearbyState.LeftBy(migration.Skip(at)),
                convention,
                NearbyState.FoundBy(earlier)
            ),
            PhysicalLowering.TablesOf(
                step.After,
                NearbyState.LeftBy(migration.Skip(at + 1)),
                convention,
                NearbyState.FoundBy([.. earlier, new ReplayUnit(step)])
            )
        );
    }
}
