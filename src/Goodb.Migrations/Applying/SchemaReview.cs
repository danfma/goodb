using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// What a database that has the migrations lacks of what <c>baseline</c>, <c>apply</c> and <c>status</c> look at: the
/// policies (041) and the indexes (063).
/// </summary>
/// <param name="Policies">What is missing of the policies, and what widens them.</param>
/// <param name="Indexes">One line for each index that is missing or is another one.</param>
internal sealed record SchemaReview(PolicyReview Policies, IReadOnlyList<string> Indexes)
{
    /// <summary>The review of a database that is not looked at.</summary>
    public static SchemaReview None { get; } = new(new PolicyReview([], []), []);

    public IReadOnlyList<string> Notes => [.. Policies.Notes, .. Indexes];

    /// <param name="session">A session of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="script">The command that writes their SQL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<SchemaReview> OfAsync(
        IDbSession session,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        ScriptCommand script,
        CancellationToken cancellationToken
    )
    {
        var database = source.Sequence.Database;

        var policies = await PolicyReview
            .OfAsync(database.TablesOf(session), source, applied, script, cancellationToken)
            .ConfigureAwait(false);

        var indexes = await IndexReview
            .OfAsync(database.IndexesOf(session), source, applied, cancellationToken)
            .ConfigureAwait(false);

        return new SchemaReview(policies, indexes);
    }

    /// <summary>Whether the migrations of the directory have anything to look for, which a session is opened for.</summary>
    public static bool IsAskedOf(IMigrationSource source)
    {
        var translation = source.Sequence.Database.Translation;
        var all = source.Sequence.Migrations.Select(x => x.File.Name).ToList();

        return source
            .TablesAfter(all)
            .Any(x => x.Declared.Policies.Count > 0 || translation.IndexesKept(x).Count > 0);
    }
}
