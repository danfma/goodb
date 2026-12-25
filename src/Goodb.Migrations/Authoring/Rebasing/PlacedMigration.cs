using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>A migration in the place that it will have, with what its line of the lock will say.</summary>
/// <param name="File">The file as it is now.</param>
/// <param name="Hash">The hash of the line: that of the file, or the one that the line keeps.</param>
/// <param name="LanguageVersion">The version of the language of the line.</param>
/// <param name="IsMoved">Whether it is one that goes after the others, whose hash is that of its file.</param>
internal sealed record PlacedMigration(
    NumberedMigration File,
    MigrationHash Hash,
    MigrationLanguageVersion LanguageVersion,
    bool IsMoved
);
