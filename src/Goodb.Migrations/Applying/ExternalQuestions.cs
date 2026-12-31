using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>What is external, as a database is asked for it: under the name that it has at each moment.</summary>
/// <param name="BeforeAll">It, before any of the migrations runs.</param>
/// <param name="AtItsFile">It, right before the migration that declares it.</param>
/// <param name="DeclaredBy">That migration, or null when the database has it already.</param>
/// <param name="IsPutOff">
/// Whether a migration before that one has SQL that may make it, so that it is not asked for before.
/// </param>
internal sealed record ExternalQuestion(
    PhysicalTable BeforeAll,
    PhysicalTable AtItsFile,
    MigrationName? DeclaredBy,
    bool IsPutOff
);

/// <summary>What a database is asked about what is external, before the pending migrations and between them (#331).</summary>
/// <param name="All">
/// Every one that the database has to have, as the last migration leaves it: what <c>status</c> looks for.
/// </param>
/// <param name="Questions">The same, with when each is asked for.</param>
internal sealed record ExternalQuestions(
    IReadOnlyList<PhysicalTable> All,
    IReadOnlyList<ExternalQuestion> Questions
)
{
    public static ExternalQuestions None { get; } = new([], []);

    /// <summary>What is asked for before the first migration runs.</summary>
    public IReadOnlyList<PhysicalTable> BeforeAll =>
        [.. Questions.Where(x => !x.IsPutOff).Select(x => x.BeforeAll)];

    /// <summary>What a run asks for right before this migration, and has not asked for before.</summary>
    public IReadOnlyList<PhysicalTable> PutOffTo(MigrationName migration) =>
        [.. Questions.Where(x => x.IsPutOff && x.DeclaredBy == migration).Select(x => x.AtItsFile)];

    /// <summary>
    /// What this migration declares. A script asks for it there whether or not it did so before: where the database has the
    /// first of its migrations, the block of that one is aborted, and what it asked with it.
    /// </summary>
    public IReadOnlyList<PhysicalTable> DeclaredBy(MigrationName migration) =>
        [.. Questions.Where(x => x.DeclaredBy == migration).Select(x => x.AtItsFile)];
}
