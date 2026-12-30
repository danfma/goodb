using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What a database that has the migrations lacks of what <c>baseline</c>, <c>apply</c> and <c>status</c> look at: the
/// policies (041), the indexes (063), the foreign key delete rules (084), and the table constraints (<c>ORM645</c>).
/// </summary>
/// <param name="Policies">What is missing of the policies, and what widens them.</param>
/// <param name="Indexes">Indexes that are missing or differ, and warnings about partial index conditions.</param>
/// <param name="ForeignKeys">Foreign key delete rule mismatches and remarks.</param>
/// <param name="Constraints">Constraints that are missing (<c>ORM645</c>), and <c>NOT VALID</c> warnings.</param>
internal sealed record SchemaReview(
    PolicyReview Policies,
    IndexReview Indexes,
    ForeignKeyReview ForeignKeys,
    ConstraintReview Constraints
)
{
    /// <summary>The review of a database that is not looked at.</summary>
    public static SchemaReview None { get; } =
        new(
            new PolicyReview([], []),
            new IndexReview([], []),
            ForeignKeyReview.Empty,
            ConstraintReview.Empty
        );

    public IReadOnlyList<string> Notes =>
        [.. Policies.Notes, .. Indexes.Notes, .. ForeignKeys.Notes, .. Constraints.Notes];

    /// <param name="session">A session of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="script">The command that writes their SQL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="compareIndexConditions">Whether to compare predicates of matching partial indexes.</param>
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
        var tables = database.TablesOf(session);

        var policies = await PolicyReview
            .OfAsync(tables, source, applied, script, cancellationToken)
            .ConfigureAwait(false);

        var indexes = await IndexReview
            .OfAsync(
                database.IndexesOf(session),
                source,
                applied,
                compareIndexConditions,
                cancellationToken
            )
            .ConfigureAwait(false);

        var catalogReview = await database
            .ConstraintsOf(session)
            .ReviewAsync(source.TablesAfter(applied), cancellationToken)
            .ConfigureAwait(false);

        return new SchemaReview(
            policies,
            indexes,
            catalogReview.ForeignKeys,
            catalogReview.Constraints
        );
    }

    /// <summary>Whether the migrations of the directory have anything to look for, which a session is opened for.</summary>
    public static bool IsAskedOf(IMigrationSource source)
    {
        var translation = source.Sequence.Database.Translation;
        var all = source.Sequence.Migrations.Select(x => x.File.Name).ToList();

        return source
            .TablesAfter(all)
            .Any(x =>
                x.Declared.Policies.Count > 0
                || translation.IndexesKept(x).Count > 0
                || translation.ConstraintsKept(x).Count > 0
                || x.ForeignKeys.Count > 0
            );
    }
}
