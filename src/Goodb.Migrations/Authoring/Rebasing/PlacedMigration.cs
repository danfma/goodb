using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>A migration in the place that it will have, with what its line of the lock will say.</summary>
/// <param name="File">The file as it is now.</param>
/// <param name="Hash">The hash of the line.</param>
/// <param name="HeldTo">The hash that the file is compared with, to say that it changed.</param>
/// <param name="LanguageVersion">The version of the language of the line.</param>
internal sealed record PlacedMigration(
    NumberedMigration File,
    MigrationHash Hash,
    MigrationHash HeldTo,
    MigrationLanguageVersion LanguageVersion
)
{
    /// <summary>Whether a lock has a line for it already; a file that none has is new.</summary>
    public required bool IsRecorded { get; init; }

    /// <summary>One whose line is written from its file.</summary>
    public static PlacedMigration Of(NumberedMigration file, bool isRecorded)
    {
        var hash = MigrationHash.Of(file.Text);

        return new PlacedMigration(file, hash, hash, MigrationLanguageVersion.Current)
        {
            IsRecorded = isRecorded,
        };
    }
}
