using System;
using System.Linq;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>A file of a directory of migrations, a migration or the lock, as it is given.</summary>
internal readonly record struct MigrationDirectoryFile(string Path, string Text)
{
    /// <summary>Whether the file of <paramref name="path"/> is one that <see cref="MigrationSet.Read"/> looks at.</summary>
    public static bool IsOne(string path) => IsMigration(path) || IsLock(path);

    public static bool IsMigration(string path) =>
        path.EndsWith(MigrationFileName.Extension, StringComparison.Ordinal);

    public static bool IsLock(string path) =>
        string.Equals(
            path.Split('/', '\\').Last(),
            MigrationLock.FileName,
            StringComparison.Ordinal
        );
}
