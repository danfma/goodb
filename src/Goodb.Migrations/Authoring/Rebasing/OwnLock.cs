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
/// conflict in it, so it gives no order, only its headers and the lines by the name they are of.
/// </summary>
internal sealed class OwnLock
{
    private const string HeaderStart = MigrationLock.Magic + " ";

    private readonly string _path;
    private readonly string[] _lines;

    private OwnLock(string path, string? text)
    {
        _path = path;
        Text = text;

        _lines = text is null
            ? []
            : [.. text.TrimStart('\uFEFF').Split('\n').Select(x => x.TrimEnd('\r'))];
    }

    /// <summary>The text as it is, or null when there is no lock.</summary>
    public string? Text { get; }

    /// <summary>The first lines that it has, each once: more than one when a conflict is about them.</summary>
    private IReadOnlyList<string> Headers =>
        [.. _lines.Where(IsHeader).Distinct(StringComparer.Ordinal)];

    /// <summary>The first line of each name. Of a conflict that is the one of the side that was checked out.</summary>
    public IReadOnlyDictionary<MigrationName, LockEntry> Lines()
    {
        var lines = new Dictionary<MigrationName, LockEntry>();

        foreach (var entry in LineReadings().SelectMany(x => x.Lock?.Entries.ToArray() ?? []))
        {
            lines.TryAdd(entry.Name, entry);
        }

        return lines;
    }

    /// <summary><c>ORM248</c> for a line of a language that is newer than this one reads.</summary>
    public IEnumerable<DiagnosticInfo> NewerLines() =>
        LineReadings()
            .SelectMany(x => x.Diagnostics)
            .Where(x => x.Descriptor == DiagnosticDescriptors.NewerMigrationLanguage);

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
    /// <c>ORM234</c> for each name that it lists and no file has, where writing the lock again would forget it.
    /// </summary>
    public IEnumerable<DiagnosticInfo> FilelessLines(MigrationFiles files)
    {
        var present = new HashSet<MigrationName>(files.Numbered.Select(x => x.FileName.Name));

        return Lines()
            .Keys.Where(x => !present.Contains(x))
            .Select(x =>
                Mismatch(
                    $"{MigrationLock.FileName} lists '{x}', which no file has. Restore the file, or take its line out."
                )
            );
    }

    public static OwnLock From(string path, string? text) => new(path, text);

    // Each line as the only one of a lock, which is how a conflict around it does not matter.
    private IEnumerable<MigrationLockReading> LineReadings()
    {
        var header = MigrationLock.HeaderFor(NamingConvention.SnakeCase);

        return _lines
            .Where(x => x.Length > 0 && !IsHeader(x))
            .Select(x => MigrationLock.Read(_path, header + "\n" + x));
    }

    private DiagnosticInfo Mismatch(string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            new LocationInfo(_path, default, default),
            new EquatableArray<string>([message])
        );

    private static bool IsHeader(string line) =>
        line.StartsWith(HeaderStart, StringComparison.Ordinal);
}
