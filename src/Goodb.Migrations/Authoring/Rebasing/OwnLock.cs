using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration;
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
    private IReadOnlyList<LockLine> Headers =>
        [.. Sides().SelectMany(x => x).Where(IsHeader).DistinctBy(x => x.Text)];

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
            var listed = side.Select(x => MigrationLock.ReadEntry(x).Entry?.Name)
                .OfType<MigrationName>()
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

    /// <summary>
    /// What is wrong with each line that cannot be read, or is of a newer language (<c>ORM248</c>): written again from
    /// the rest, the lock would lose the line, and with it the order that it gives.
    /// </summary>
    public IEnumerable<DiagnosticInfo> UnreadableLines() =>
        Lines().Select(x => MigrationLock.ReadEntry(x).Problem).OfType<DiagnosticInfo>();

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

        var convention = MigrationLock.ConventionOf(header, out var problem);

        return (convention, problem is null ? [] : [problem]);
    }

    /// <summary>
    /// <c>ORM234</c> when a header of its own says something else than the lock that the order comes from, and
    /// <c>ORM248</c> when it is of a newer lock.
    /// </summary>
    public IEnumerable<DiagnosticInfo> HeaderProblems(NamingConvention convention)
    {
        var expected = MigrationLock.HeaderFor(convention);

        if (Headers.FirstOrDefault(x => x.Text != expected) is not { } differing)
        {
            return [];
        }

        MigrationLock.ConventionOf(differing, out var problem);

        return problem?.Descriptor == DiagnosticDescriptors.NewerMigrationLanguage
            ? [problem]
            :
            [
                Mismatch(
                    $"{MigrationLock.FileName} does not start with '{expected}', as the lock of the other branch does."
                ),
            ];
    }

    /// <summary>
    /// <c>ORM234</c> for each name that it lists and no file has, which writing it from its own lines would forget.
    /// </summary>
    public IEnumerable<DiagnosticInfo> FilelessLines(NumberedMigrations files)
    {
        var present = new HashSet<MigrationName>(files.Files.Select(x => x.FileName.Name));

        return Names
            .Where(x => !present.Contains(x))
            .Select(x =>
                Mismatch(
                    $"{MigrationLock.FileName} lists '{x}', which no file has. Restore the file, or take its line out."
                )
            );
    }

    public static OwnLock From(string path, string? text) => new(path, text);

    // The lock as each side of its conflicts has it, without the markers and the common base; itself when there are
    // none.
    private IReadOnlyList<IReadOnlyList<LockLine>> Sides()
    {
        var ours = new List<LockLine>();
        var theirs = new List<LockLine>();
        IReadOnlyList<List<LockLine>> into = [ours, theirs];

        foreach (var line in MigrationLock.LinesOf(_path, Text ?? string.Empty))
        {
            if (StartsMarker(line, "<<<<<<<"))
            {
                into = [ours];
            }
            else if (StartsMarker(line, "|||||||"))
            {
                into = [];
            }
            else if (StartsMarker(line, "======="))
            {
                into = [theirs];
            }
            else if (StartsMarker(line, ">>>>>>>"))
            {
                into = [ours, theirs];
            }
            else if (line.Text.Length > 0)
            {
                foreach (var side in into)
                {
                    side.Add(line);
                }
            }
        }

        return [ours, theirs];
    }

    // Ours first, then what only theirs has.
    private IEnumerable<LockLine> Lines() =>
        Sides().SelectMany(x => x).DistinctBy(x => x.Text).Where(x => !IsHeader(x));

    private IEnumerable<LockEntry> Entries() =>
        Lines().Select(x => MigrationLock.ReadEntry(x).Entry).OfType<LockEntry>();

    private DiagnosticInfo Mismatch(string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            new LocationInfo(_path, default, default),
            new EquatableArray<string>([message])
        );

    private static bool IsHeader(LockLine line) =>
        line.Text.StartsWith(HeaderStart, StringComparison.Ordinal);

    private static bool StartsMarker(LockLine line, string marker) =>
        line.Text.StartsWith(marker, StringComparison.Ordinal);
}
