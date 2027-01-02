using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What a database that has the migrations lacks of what <c>baseline</c>, <c>apply</c> and <c>status</c> look at: the
/// policies (041), the indexes (063), the foreign key delete rules (084), the table constraints and the defaults (<c>ORM645</c>), and the views (099).
/// </summary>
/// <param name="Tables">The tables and columns that are not there (<c>ORM665</c>), of which nothing else is said.</param>
/// <param name="Policies">What is missing of the policies, and what widens them.</param>
/// <param name="Indexes">Indexes that are missing or differ, and warnings about partial index conditions.</param>
/// <param name="ForeignKeys">Foreign key delete rule mismatches and remarks.</param>
/// <param name="Constraints">Constraints that are missing (<c>ORM645</c>), and <c>NOT VALID</c> warnings.</param>
/// <param name="Defaults">Columns whose <c>DEFAULT</c> is missing or is another one (125).</param>
/// <param name="Views">Views that are missing or are not what the migrations made (<c>ORM691</c>), and those of another query.</param>
internal sealed record SchemaReview(
    TableReview Tables,
    PolicyReview Policies,
    IndexReview Indexes,
    ForeignKeyReview ForeignKeys,
    ConstraintReview Constraints,
    DefaultReview Defaults,
    ViewReview Views
)
{
    /// <summary>The review of a database that is not looked at.</summary>
    public static SchemaReview None { get; } =
        new(
            new TableReview([], []),
            new PolicyReview([], []),
            IndexReview.Empty,
            ForeignKeyReview.Empty,
            ConstraintReview.Empty,
            DefaultReview.Empty,
            ViewReview.Empty
        );

    public IReadOnlyList<string> Notes =>
        [
            .. Tables.Lacking,
            .. Tables.Warnings,
            .. Policies.Notes,
            .. Indexes.Notes,
            .. ForeignKeys.Notes,
            .. Constraints.Notes,
            .. Defaults.Notes,
            .. Views.Notes,
        ];

    /// <param name="session">A session of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="script">The command that writes their SQL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="compareIndexConditions">Whether to compare predicates of matching partial indexes, and the queries of views.</param>
    public static async ValueTask<SchemaReview> OfAsync(
        IDbSession session,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        ScriptCommand script,
        CancellationToken cancellationToken,
        bool compareIndexConditions = false
    )
    {
        var database = source.Sequence.Database;
        var catalog = database.TablesOf(session);

        var tables = await TableReview
            .OfAsync(catalog, source, applied, cancellationToken)
            .ConfigureAwait(false);

        var policies = await PolicyReview
            .OfAsync(catalog, source, tables, applied, script, cancellationToken)
            .ConfigureAwait(false);

        var views = await ViewReview
            .OfAsync(
                database.ViewsOf(session),
                source,
                applied,
                comparesQueries: compareIndexConditions,
                cancellationToken
            )
            .ConfigureAwait(false);

        var indexes = await IndexReview
            .OfAsync(
                database.IndexesOf(session),
                source,
                tables.Reachable,
                views.There,
                applied,
                compareIndexConditions,
                cancellationToken
            )
            .ConfigureAwait(false);

        var catalogReview = await database
            .ConstraintsOf(session)
            .ReviewAsync(tables.Reachable, cancellationToken)
            .ConfigureAwait(false);

        var defaults = await database
            .DefaultsOf(session)
            .ReviewAsync(
                [.. tables.Reachable, .. ExternalTablesOf(source, applied, tables.Reachable)],
                source.KeptColumnsAfter(applied),
                cancellationToken
            )
            .ConfigureAwait(false);

        return new SchemaReview(
            tables,
            policies,
            indexes,
            catalogReview.ForeignKeys,
            catalogReview.Constraints,
            defaults,
            views
        );
    }

    /// <summary>Whether the migrations of the directory have anything to look for, which a session is opened for.</summary>
    public static bool IsAskedOf(IMigrationSource source)
    {
        var all = source.Sequence.Migrations.Select(x => x.File.Name).ToList();

        // Each table is looked for, whatever else it has, and the defaults of those of external entities (125).
        return source.TablesAfter(all).Count > 0
            || source.Sequence.Externals.Before([]).All.Count > 0;
    }

    // Those that 'ORM436' asks for, whose defaults an insert leaves to them as well (125).
    private static IEnumerable<PhysicalTable> ExternalTablesOf(
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        IReadOnlyList<PhysicalTable> reachable
    )
    {
        var own = reachable.Select(x => x.Table).ToHashSet();

        var fromApplied = source
            .ExternalTablesAfter(applied)
            .Where(x => !x.External!.IsView && !own.Contains(x.Table))
            .ToList();

        var seen = fromApplied.Select(x => x.Id).ToHashSet();

        var pending = source
            .Sequence.Migrations.Where(x => !applied.Contains(x.File.Name))
            .ToList();

        var beforePending = source
            .Sequence.Externals.Before(pending)
            .BeforeAll.Select(x => x.Table)
            .Where(x => !x.External!.IsView && !own.Contains(x.Table) && seen.Add(x.Id));

        return [.. fromApplied, .. beforePending];
    }
}
