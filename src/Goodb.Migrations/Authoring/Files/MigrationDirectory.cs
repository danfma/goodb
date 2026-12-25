using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Files;

/// <summary>
/// The directory of the migrations of a project on disk. A file is written beside its place and then moved there, so
/// that none is ever half written.
/// </summary>
internal sealed class MigrationDirectory
{
    // Without a mark of its own: a mark that a file had is in its text, and goes back as it came.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;

    public MigrationDirectory(string path) => _path = path;

    private string LockPath => Path.Combine(_path, MigrationLock.FileName);

    /// <summary>The migrations and the lock; none when there is no directory yet.</summary>
    public IReadOnlyList<MigrationDirectoryFile> Read() =>
        Directory.Exists(_path)
            ?
            [
                .. Directory
                    .EnumerateFiles(_path)
                    .Where(MigrationDirectoryFile.IsOne)
                    .Order(System.StringComparer.Ordinal)
                    .Select(x => new MigrationDirectoryFile(
                        x,
                        Utf8.GetString(File.ReadAllBytes(x))
                    )),
            ]
            : [];

    /// <summary>
    /// Writes one more migration, which is never one that there is, and then the lock that lists it. When the lock
    /// cannot be written the migration is taken away again, so that the two still agree.
    /// </summary>
    /// <returns>The path of the migration.</returns>
    public string Add(MigrationFileName fileName, string migration, string lockText)
    {
        Directory.CreateDirectory(_path);
        var path = Path.Combine(_path, fileName.FileName);
        Write(path, migration, overwrite: false);

        try
        {
            WriteLock(lockText);
        }
        catch
        {
            File.Delete(path);

            throw;
        }

        return path;
    }

    /// <summary>
    /// Gives a migration another file name, in one step: an interruption leaves it under one of the two names.
    /// </summary>
    public void Rename(MigrationFileName from, MigrationFileName to)
    {
        var target = Path.Combine(_path, to.FileName);

        if (File.Exists(target))
        {
            throw new IOException($"'{target}' is there already, so no file takes its name.");
        }

        // With 'overwrite' this is one rename. Without it, .NET makes a link and then removes the old name on Unix,
        // and an interruption between the two would leave the migration twice.
        File.Move(Path.Combine(_path, from.FileName), target, overwrite: true);
    }

    /// <summary>Puts a new text in the place of the lock.</summary>
    public void WriteLock(string text) => Write(LockPath, text, overwrite: true);

    // The name of the file that is written beside is none that is read as a migration or as the lock.
    private static void Write(string path, string text, bool overwrite)
    {
        var beside = path + ".writing";

        try
        {
            using (var stream = File.Create(beside))
            {
                stream.Write(Utf8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            File.Move(beside, path, overwrite);
        }
        finally
        {
            File.Delete(beside);
        }
    }
}
