using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>
/// The lock of the directory that is rebased, as far as it can be trusted: a merge may have left the markers of a
/// conflict in it, so it gives no order to the rebase. It gives its headers, its lines by the name they are of, and an
/// order that the one of the files must not go against.
/// </summary>
internal sealed class OwnLock
{
    private const string HeaderStart = MigrationLock.Magic + " ";

    private readonly string _path;

    private OwnLock(string path, string? text)
    {
        _path = path;
        Text = text;
    }

    /// <summary>The text as it is, or null when there is no lock.</summary>
    public string? Text { get; }

    /// <summary>The first lines that it has, each once: more than one when a conflict is about them.</summary>
    private IReadOnlyList<string> Headers =>
        [.. Sides().SelectMany(x => x).Where(IsHeader).Distinct(StringComparer.Ordinal)];

    /// <summary>The names that have a line.</summary>
    public IReadOnlyList<MigrationName> Names => [.. Entries().Select(x => x.Name).Distinct()];

    /// <summary>
    /// The line of that name, or null. When a conflict left two, the one that has the hash of the file as it is.
    /// </summary>
    public LockEntry? LineOf(MigrationName name, MigrationHash current)
    {
        var lines = Entries().Where(x => x.Name == name).ToList();

        return lines.FirstOrDefault(x => x.Hash == current) ?? lines.FirstOrDefault();
    }

    /// <summary>
    /// <c>ORM234</c> when the lock, on one side of a conflict or without any, lists two of those the other way round.
    /// So it is after the second commit of a <c>git rebase</c>, whose file has a number that is below the one that the
    /// first one has by then.
    /// </summary>
    public IEnumerable<DiagnosticInfo> OrderProblems(IReadOnlyList<MigrationName> order)
    {
        var places = order.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i);

        foreach (var side in Sides())
        {
            var listed = side.SelectMany(x => Reading(x).Lock?.Entries.ToArray() ?? [])
                .Select(x => x.Name)
                .Where(places.ContainsKey)
                .ToList();

            var reversed = listed
                .Zip(listed.Skip(1))
                .FirstOrDefault(x => places[x.First] > places[x.Second]);

            if (reversed != default)
            {
                return
                [
                    Mismatch(
                        $"{MigrationLock.FileName} lists '{reversed.First}' before '{reversed.Second}', and their "
                            + "numbers say the other order, so their order is not known. Rename the files to numbers "
                            + "that are free, in the order they have to run, with the lines of the lock in that order, "
                            + "then run rebase again."
                    ),
                ];
            }
        }

        return [];
    }

    /// <summary><c>ORM248</c> for a line of a language that is newer than this one reads.</summary>
    public IEnumerable<DiagnosticInfo> NewerLines() =>
        Unreadable().Where(x => x.Descriptor == DiagnosticDescriptors.NewerMigrationLanguage);

    /// <summary>
    /// The naming convention of its header, for a rebase that has no other lock to take it from; or why it has none.
    /// </summary>
    public (NamingConvention? Convention, IReadOnlyList<DiagnosticInfo> Diagnostics) Convention()
    {
        if (Headers is not [var header])
        {
            return (
                null,
                [
                    Mismatch(
                        $"{MigrationLock.FileName} has to have one first line to say the naming convention. Restore "
                            + "the file from version control."
                    ),
                ]
            );
        }

        var reading = MigrationLock.Read(_path, header);

        return (reading.Lock?.Convention, [.. reading.Diagnostics]);
    }

    /// <summary>
    /// <c>ORM234</c> when a header of its own says something else than the lock that the order comes from, and
    /// <c>ORM248</c> when it is of a newer lock.
    /// </summary>
    public IEnumerable<DiagnosticInfo> HeaderProblems(NamingConvention convention)
    {
        var expected = MigrationLock.HeaderFor(convention);

        if (Headers.FirstOrDefault(x => x != expected) is not { } differing)
        {
            return [];
        }

        var newer = MigrationLock
            .Read(_path, differing)
            .Diagnostics.Where(x => x.Descriptor == DiagnosticDescriptors.NewerMigrationLanguage)
            .ToList();

        return newer.Count > 0
            ? newer
            :
            [
                Mismatch(
                    $"{MigrationLock.FileName} does not start with '{expected}', as the lock of the other branch does."
                ),
            ];
    }

    /// <summary>
    /// What writing the lock again from its own lines would forget: a line that cannot be read, and <c>ORM234</c> for
    /// each name that it lists and no file has.
    /// </summary>
    public IEnumerable<DiagnosticInfo> ForgottenLines(MigrationFiles files)
    {
        var present = new HashSet<MigrationName>(files.Numbered.Select(x => x.FileName.Name));

        var fileless = Names
            .Where(x => !present.Contains(x))
            .Select(x =>
                Mismatch(
                    $"{MigrationLock.FileName} lists '{x}', which no file has. Restore the file, or take its line out."
                )
            );

        return Unreadable()
            .Where(x => x.Descriptor != DiagnosticDescriptors.NewerMigrationLanguage)
            .Concat(fileless);
    }

    public static OwnLock From(string path, string? text) => new(path, text);

    // The lock as each side of its conflicts has it, without the markers and the common base; itself when there are
    // none.
    private IReadOnlyList<IReadOnlyList<string>> Sides()
    {
        var ours = new List<string>();
        var theirs = new List<string>();
        IReadOnlyList<List<string>> into = [ours, theirs];

        foreach (var line in (Text ?? string.Empty).TrimStart('\uFEFF').Split('\n'))
        {
            var text = line.TrimEnd('\r');

            if (StartsMarker(text, "<<<<<<<"))
            {
                into = [ours];
            }
            else if (StartsMarker(text, "|||||||"))
            {
                into = [];
            }
            else if (StartsMarker(text, "======="))
            {
                into = [theirs];
            }
            else if (StartsMarker(text, ">>>>>>>"))
            {
                into = [ours, theirs];
            }
            else if (text.Length > 0)
            {
                foreach (var side in into)
                {
                    side.Add(text);
                }
            }
        }

        return [ours, theirs];
    }

    // Ours first, then what only theirs has.
    private IEnumerable<string> Lines() =>
        Sides().SelectMany(x => x).Distinct(StringComparer.Ordinal).Where(x => !IsHeader(x));

    private IEnumerable<LockEntry> Entries() =>
        Lines().SelectMany(x => Reading(x).Lock?.Entries.ToArray() ?? []);

    private IEnumerable<DiagnosticInfo> Unreadable() =>
        Lines().SelectMany(x => Reading(x).Diagnostics);

    // A line as the only one of a lock, so that what is around it does not matter.
    private MigrationLockReading Reading(string line) =>
        MigrationLock.Read(
            _path,
            IsHeader(line)
                ? line
                : MigrationLock.HeaderFor(NamingConvention.SnakeCase) + "\n" + line
        );

    private DiagnosticInfo Mismatch(string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            new LocationInfo(_path, default, default),
            new EquatableArray<string>([message])
        );

    private static bool IsHeader(string line) =>
        line.StartsWith(HeaderStart, StringComparison.Ordinal);

    private static bool StartsMarker(string line, string marker) =>
        line.StartsWith(marker, StringComparison.Ordinal);
}
