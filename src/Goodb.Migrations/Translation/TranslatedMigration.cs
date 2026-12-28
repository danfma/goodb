using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The changes that go to the database together, with the tables as they were before them and as they are after them: a
/// database that rebuilds a table needs the whole of it.
/// </summary>
/// <remarks>
/// A <c>declare</c> is one unit, with what it states as dropped and all of its <c>sql</c> blocks: what the SQL of a person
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
    /// <summary>
    /// The first call of a function that has no name for the database, with its line, or null. No migration runs
    /// before one that has it.
    /// </summary>
    public string? UnnamedCall { get; init; }

    /// <summary>Every change of the migration, in order.</summary>
    public IReadOnlyList<SourcedChange> Changes => [.. Units.SelectMany(x => x.Changes)];

    /// <summary>
    /// Whether any table of the database before or after a unit of this migration has
    /// <c>FORCE ROW LEVEL SECURITY</c> (082).
    /// </summary>
    public bool HasForcedTables =>
        Units.Any(u =>
            u.Before.Any(t => t.Declared.Policies.Any(p => p.IsForced))
            || u.After.Any(t => t.Declared.Policies.Any(p => p.IsForced))
        );
}
