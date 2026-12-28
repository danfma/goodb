using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring;

/// <summary>The place of the migration that follows those of a directory.</summary>
/// <param name="Files">The migrations and the lock of the directory.</param>
/// <param name="Name">The name of the next one.</param>
/// <param name="Number">Its number.</param>
/// <param name="Convention">The naming convention of the project.</param>
/// <param name="Target">The databases that the project says its schema runs on (077).</param>
internal sealed record NextMigration(
    IReadOnlyList<MigrationDirectoryFile> Files,
    MigrationName Name,
    int Number,
    NamingConvention Convention,
    TargetDatabase Target = TargetDatabase.Every
)
{
    /// <summary>The file of that text, and the lock that then lists it.</summary>
    public ProposedFile With(string text)
    {
        var file = MigrationFileName.Of(Number, Name);

        var oldLock = Files
            .Where(x => MigrationDirectoryFile.IsLock(x.Path))
            .Select(x => x.Text)
            .FirstOrDefault();

        return new ProposedFile(
            file,
            text,
            LockText.WithLine(oldLock, Convention, file.Name, text)
        );
    }

    /// <summary>The directory as it is with that file written.</summary>
    public ReplayedDirectory ReadWith(ProposedFile proposed) =>
        ReplayedDirectory.Read(
            [
                .. Files.Where(x => !MigrationDirectoryFile.IsLock(x.Path)),
                new MigrationDirectoryFile(proposed.FileName.FileName, proposed.Text),
                new MigrationDirectoryFile(MigrationLock.FileName, proposed.LockText),
            ],
            Convention,
            Target
        );
}
