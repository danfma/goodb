using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The changes that go to the database together, with the tables as they were before them and as they are after them: a
/// database that rebuilds a table needs the whole of it.
/// </summary>
/// <remarks>
/// A <c>declare</c> is the exception to a chain of states: the unit of what it states as dropped holds the whole of its
/// transition, and each of its <c>sql</c> blocks holds the tables before it on both sides, since what the SQL of a person
/// leaves halfway is not known.
/// </remarks>
/// <param name="Changes">What runs, in order; none for a statement that changes the model alone.</param>
/// <param name="Before">The tables before them.</param>
/// <param name="After">The tables after them.</param>
internal sealed record TranslatedUnit(
    IReadOnlyList<SourcedChange> Changes,
    IReadOnlyList<PhysicalTable> Before,
    IReadOnlyList<PhysicalTable> After
);

/// <summary>What one migration does to a database.</summary>
/// <param name="File">The migration.</param>
/// <param name="Units">What it does, in order.</param>
/// <param name="Problem">Why there is no SQL for it (<c>ORM243</c>), with the line, or null.</param>
/// <param name="Skipped">The <c>sql</c> blocks that name other databases alone, as <c>line 3</c>.</param>
internal sealed record TranslatedMigration(
    MigrationFile File,
    IReadOnlyList<TranslatedUnit> Units,
    string? Problem,
    IReadOnlyList<int> Skipped
)
{
    /// <summary>Every change of the migration, in order.</summary>
    public IReadOnlyList<SourcedChange> Changes => [.. Units.SelectMany(x => x.Changes)];
}
