using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration lock</c> (specs/031): rewrites the hashes of the lock that are stale, and adds the lines of the
/// files that come after all of its own. A lock that disagrees with the directory in more than that is told and left.
/// </summary>
internal sealed class LockRefresh
{
    private readonly AuthoredDirectory _directory;

    private readonly TargetDatabase _said;

    /// <param name="directory">The directory of the migrations.</param>
    /// <param name="said">The databases of the project; without one, those of every one (095).</param>
    public LockRefresh(AuthoredDirectory directory, TargetDatabase said = TargetDatabase.Every)
    {
        _directory = directory;
        _said = said;
    }

    public AuthoringResult Run()
    {
        var given = _directory.Read();
        var asGiven = MigrationSet.Read(given);
        var files = WithAdded(given, asGiven);
        var set = MigrationSet.Read(files);
        var errors = set.Diagnostics.Where(x => x.IsError).ToList();

        // What only a recorded file may still say is not given a line.
        errors.AddRange(
            asGiven
                .Added.SelectMany(x =>
                    MigrationParser.Parse(x.Path, x.Text, isAdded: true).Diagnostics
                )
                .Where(x => x.IsError && x.IsToldFor(_said))
        );

        if (errors.Count > 0 || set.Lock is not { } read)
        {
            return new AuthoringResult(errors);
        }

        var text = files.First(x => x.Path == read.Path).Text;
        var rewritten = WithHashes(text, read, set.Files.ToList());

        if (rewritten == given.First(x => x.Path == read.Path).Text)
        {
            return new AuthoringResult([]);
        }

        _directory.WriteLock(rewritten);

        return new AuthoringResult([], read.Path)
        {
            Added = [.. asGiven.Added.Select(x => x.FileName.Label)],
        };
    }

    // The files as they are once the lock has a line for each of those that were added.
    private static IReadOnlyList<MigrationDirectoryFile> WithAdded(
        IReadOnlyList<MigrationDirectoryFile> files,
        MigrationSet set
    ) =>
        set.Lock is { } read
            ?
            [
                .. files.Select(x =>
                    x.Path == read.Path ? x with { Text = WithLines(x.Text, read, set.Added) } : x
                ),
            ]
            : files;

    private static string WithLines(
        string text,
        MigrationLock read,
        IEnumerable<NumberedMigration> added
    ) =>
        added.Aggregate(
            text,
            (written, x) => LockText.WithLine(written, read.Convention, x.FileName.Name, x.Text)
        );

    // Each line stays as it is around its hash, with its end and whatever stands before the first one.
    private static string WithHashes(
        string text,
        MigrationLock read,
        IReadOnlyList<NumberedMigration> migrations
    )
    {
        var lines = text.Split('\n');

        foreach (var entry in read.Entries)
        {
            var migration = migrations.First(x => x.FileName.Name == entry.Name);
            var line = entry.Line - 1;

            lines[line] = lines[line].Replace(entry.Hash, MigrationHash.Of(migration.Text));
        }

        return string.Join('\n', lines);
    }
}
