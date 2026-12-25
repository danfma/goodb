using System.Text;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Files;

/// <summary>The directory of the migrations of a project on disk, to read.</summary>
internal sealed class MigrationDirectory(string path)
{
    public string Path { get; } = path;

    /// <summary>
    /// The migrations and the lock, none when there is no directory yet. Each text is that of the bytes, with a byte order
    /// mark when the file has one, and each path has <c>/</c> between its parts.
    /// </summary>
    public IReadOnlyList<MigrationDirectoryFile> Read() =>
        Directory.Exists(Path)
            ?
            [
                .. Directory
                    .EnumerateFiles(Path)
                    .Where(MigrationDirectoryFile.IsOne)
                    .Order(StringComparer.Ordinal)
                    .Select(x => new MigrationDirectoryFile(
                        x.Replace('\\', '/'),
                        Encoding.UTF8.GetString(File.ReadAllBytes(x))
                    )),
            ]
            : [];
}
