using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>What a pending migration declares external, as the database is asked for it right before that one.</summary>
/// <param name="DeclaredBy">The migration.</param>
/// <param name="Asked">What is asked for.</param>
/// <param name="IsPutOff">
/// Whether a pending migration before that one has SQL that may make it, so that it is not asked for before.
/// </param>
internal sealed record ExternalQuestion(
    MigrationName DeclaredBy,
    AskedExternal Asked,
    bool IsPutOff
);

/// <summary>What a database is asked about what is external, before the pending migrations and between them (#331).</summary>
/// <param name="All">
/// Every one that the database has to have, as the last migration leaves it: what <c>status</c> looks for.
/// </param>
/// <param name="BeforeAll">What is asked for before the first migration runs.</param>
/// <param name="AtTheirFiles">What each pending migration declares.</param>
internal sealed record ExternalQuestions(
    IReadOnlyList<AskedExternal> All,
    IReadOnlyList<AskedExternal> BeforeAll,
    IReadOnlyList<ExternalQuestion> AtTheirFiles
)
{
    public static ExternalQuestions None { get; } = new([], [], []);

    /// <summary>What a run asks for right before this migration, and has not asked for before.</summary>
    public IReadOnlyList<AskedExternal> PutOffTo(MigrationName migration) =>
        [.. AtTheirFiles.Where(x => x.IsPutOff && x.DeclaredBy == migration).Select(x => x.Asked)];

    /// <summary>
    /// What this migration declares. A script asks for it there whether or not it did so before: where the database has the
    /// first of its migrations, the block of that one is aborted, and what it asked with it.
    /// </summary>
    public IReadOnlyList<AskedExternal> DeclaredBy(MigrationName migration) =>
        [.. AtTheirFiles.Where(x => x.DeclaredBy == migration).Select(x => x.Asked)];
}
