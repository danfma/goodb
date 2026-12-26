using System;
using System.Linq;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>A file of a directory of migrations, a migration or the lock, as it is given.</summary>
internal readonly record struct MigrationDirectoryFile(string Path, string Text)
{
    /// <summary>Whether the file of <paramref name="path"/> is one that <see cref="MigrationSet.Read"/> looks at.</summary>
    public static bool IsOne(string path) => IsMigrationOfEitherExtension(path) || IsLock(path);

    /// <summary>
    /// A file with the former extension is one too: it is no migration that can be replayed, and what reads the
    /// directory has to say so.
    /// </summary>
    public static bool IsMigrationOfEitherExtension(string path) =>
        path.EndsWith(MigrationFileName.Extension, StringComparison.Ordinal)
        || path.EndsWith(MigrationFileName.FormerExtension, StringComparison.Ordinal);

    public static bool IsLock(string path) =>
        string.Equals(
            path.Split('/', '\\').Last(),
            MigrationLock.FileName,
            StringComparison.Ordinal
        );
}
