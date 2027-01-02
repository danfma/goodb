using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Status;

/// <summary>How a database and a project stand to the migrations; each that holds.</summary>
[Flags]
internal enum Standing
{
    UpToDate = 0,
    Pending = 1,
    Drift = 2,
    Diverged = 4,
}

/// <summary>What <c>status</c> found (031).</summary>
internal sealed record MigrationStatus
{
    /// <summary>The migrations that the database does not have, as their labels.</summary>
    public IReadOnlyList<string> Pending { get; init; } = [];

    /// <summary>
    /// Why the database and the files do not agree: its history (<c>ORM240</c>, <c>ORM241</c>, <c>ORM242</c>,
    /// <c>ORM246</c>), a table of an external entity (<c>ORM436</c>), a policy that a table lacks (<c>ORM554</c>), an
    /// index that is missing or is another one (<c>ORM574</c>), a foreign key delete rule or referenced key that
    /// differs (<c>ORM598</c>), a constraint that the database lacks or has as a deferrable one, or a default that it
    /// lacks or has otherwise (<c>ORM645</c>), a table or column that it lacks (<c>ORM665</c>), or a view that it lacks or has otherwise (<c>ORM691</c>).
    /// </summary>
    public IReadOnlyList<MigrationRefusal> Divergences { get; init; } = [];

    /// <summary>
    /// The lines of the migration that <c>create</c> would write from the schema of the project; none when it would write
    /// nothing.
    /// </summary>
    public IReadOnlyList<string> Drift { get; init; } = [];

    /// <summary>What keeps <c>create</c> from writing for the project, and so from saying what drift there is.</summary>
    public IReadOnlyList<DiagnosticInfo> ProjectProblems { get; init; } = [];

    /// <summary>
    /// False without the schema of a project, or while something keeps <c>create</c> from writing for it: then nothing is
    /// known of drift.
    /// </summary>
    public bool IsDriftLookedAt { get; init; }

    /// <summary>False without a connection: then nothing is known of what is pending or diverged.</summary>
    public bool IsDatabaseLookedAt { get; init; }

    /// <summary>
    /// The functions that the project declares and the database does not have (043); none without a database or a
    /// project.
    /// </summary>
    public IReadOnlyList<string> MissingFunctions { get; init; } = [];

    /// <summary>What the migrations keep, as the files say.</summary>
    public IReadOnlyList<string> Kept { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// What was found. It is <see cref="Standing.UpToDate"/> too for what was not looked at: see
    /// <see cref="IsDriftLookedAt"/> and <see cref="IsDatabaseLookedAt"/>.
    /// </summary>
    public Standing Standing =>
        (Pending.Count > 0 ? Standing.Pending : Standing.UpToDate)
        | (Drift.Count > 0 ? Standing.Drift : Standing.UpToDate)
        | (Divergences.Count > 0 ? Standing.Diverged : Standing.UpToDate);
}
