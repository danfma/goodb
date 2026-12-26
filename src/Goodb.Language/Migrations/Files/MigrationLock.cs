using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>A line of the file as it is, whatever it says.</summary>
/// <param name="Text">The line, without its end.</param>
/// <param name="Number">Which line it is, from one.</param>
/// <param name="Location">Where the line is.</param>
internal sealed record LockLine(string Text, int Number, LocationInfo Location);

/// <summary>What one line gave: a migration, or why it cannot be read. One of the two is null.</summary>
/// <param name="Entry">The migration that the line names.</param>
/// <param name="Problem"><c>ORM234</c> or <c>ORM248</c>.</param>
internal sealed record LockLineReading(LockEntry? Entry, DiagnosticInfo? Problem);

/// <summary>One line of the lock.</summary>
/// <param name="Name">The name of the migration, without its number.</param>
/// <param name="Hash">The hash its file had when the line was written.</param>
/// <param name="LanguageVersion">The version of the language its file was written in.</param>
/// <param name="Line">The line of the lock, from one.</param>
/// <param name="Location">Where the line is.</param>
internal sealed record LockEntry(
    MigrationName Name,
    MigrationHash Hash,
    MigrationLanguageVersion LanguageVersion,
    int Line,
    LocationInfo Location
);

/// <summary>What <c>migrations.lock</c> gave: the lock, or why it cannot be read.</summary>
/// <param name="Lock">The lock; null when there is a diagnostic.</param>
/// <param name="Diagnostics"><c>ORM234</c> or <c>ORM248</c>.</param>
internal sealed record MigrationLockReading(
    MigrationLock? Lock,
    EquatableArray<DiagnosticInfo> Diagnostics
);

/// <summary><c>migrations.lock</c> (specs/031): a header and one line per migration, in order.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Convention">The naming convention that the migrations were written under.</param>
/// <param name="Entries">The lines that name a migration.</param>
/// <param name="EndOffset">The position in the text where a line after the last one would start.</param>
internal sealed record MigrationLock(
    string Path,
    NamingConvention Convention,
    EquatableArray<LockEntry> Entries,
    int EndOffset
)
{
    public const string FileName = "migrations.lock";

    // The version of the lock itself, not of the language of its migrations.
    private const int LockVersion = 1;

    /// <summary>The word that the first line starts with.</summary>
    public const string Magic = "goodb-migrations";
    private const string Naming = "naming=";

    private static readonly string[] ConflictMarkers = ["<<<<<<<", "|||||||", "=======", ">>>>>>>"];

    /// <summary>Where a line added after the last one would be.</summary>
    public LocationInfo End =>
        At(Path, Entries.Count == 0 ? 1 : Entries[Entries.Count - 1].Line, EndOffset, 0);

    /// <summary>The first line of the lock of migrations written under that convention.</summary>
    public static string HeaderFor(NamingConvention convention) =>
        $"{Magic} {LockVersion} {Naming}{NamingConventions.Written(convention)}";

    public static MigrationLockReading Read(string path, string text)
    {
        var lines = LinesOf(path, text);

        // A conflict makes every other complaint about the file noise.
        if (lines.FirstOrDefault(IsConflictMarker) is { } marker)
        {
            return Unreadable(
                marker.Location,
                "a Git conflict is left in it; resolve it and run 'goodb migration rebase'"
            );
        }

        var header = lines.Count > 0 ? lines[0] : new LockLine(string.Empty, 1, At(path, 0, 0, 0));

        if (ConventionOf(header, out var problem) is not { } convention)
        {
            return Refused([problem!]);
        }

        var diagnostics = new List<DiagnosticInfo>();
        var entries = EntriesOf(lines.Skip(1), diagnostics);

        return diagnostics.Count > 0
            ? Refused(diagnostics)
            : new MigrationLockReading(
                new MigrationLock(
                    path,
                    convention,
                    new EquatableArray<LockEntry>([.. entries]),
                    StartOfLineAfter(lines[lines.Count - 1], text)
                ),
                new EquatableArray<DiagnosticInfo>([])
            );
    }

    /// <summary>Reads a line that is not the first one, by itself.</summary>
    public static LockLineReading ReadEntry(LockLine line)
    {
        var fields = line.Text.Split(' ');

        if (line.Text.Length == 0)
        {
            return new LockLineReading(null, CannotRead(line.Location, "an empty line"));
        }

        if (
            fields.Length > 1
            && MigrationLanguageVersion.From(fields[fields.Length - 1]) is { IsKnown: false } newer
        )
        {
            return new LockLineReading(
                null,
                Newer(line.Location, newer, MigrationLanguageVersion.Current)
            );
        }

        return EntryOf(fields, line) is { } entry
            ? new LockLineReading(entry, null)
            : new LockLineReading(
                null,
                CannotRead(
                    line.Location,
                    $"a line is 'name sha256:… {MigrationLanguageVersion.Current}'"
                )
            );
    }

    private static List<LockEntry> EntriesOf(
        IEnumerable<LockLine> lines,
        List<DiagnosticInfo> diagnostics
    )
    {
        var entries = new List<LockEntry>();
        var names = new HashSet<MigrationName>();

        foreach (var line in lines)
        {
            var reading = ReadEntry(line);

            if (reading.Entry is not { } entry)
            {
                diagnostics.Add(reading.Problem!);
            }
            else if (!names.Add(entry.Name))
            {
                diagnostics.Add(CannotRead(line.Location, $"'{entry.Name}' is listed twice"));
            }
            else
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    // The entry that the fields of a line write, or null.
    private static LockEntry? EntryOf(string[] fields, LockLine line) =>
        fields.Length == 3
        && MigrationName.From(fields[0]) is { } name
        && MigrationHash.From(fields[1]) is { } hash
        && MigrationLanguageVersion.From(fields[2]) is { IsKnown: true } version
            ? new LockEntry(name, hash, version, line.Number, line.Location)
            : null;

    /// <summary>What the first line writes, or null with what is wrong with it.</summary>
    public static NamingConvention? ConventionOf(LockLine header, out DiagnosticInfo? problem)
    {
        var fields = header.Text.Split(' ');
        var written = fields.Length > 1 && fields[0] == Magic ? fields[1] : string.Empty;

        if (
            int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            && version > LockVersion
        )
        {
            problem = Newer(header.Location, version, LockVersion);

            return null;
        }

        var convention =
            written == LockVersion.ToString(CultureInfo.InvariantCulture)
            && fields.Length == 3
            && fields[2].StartsWith(Naming, StringComparison.Ordinal)
                ? NamingConventions.FromWritten(fields[2].Substring(Naming.Length))
                : null;

        problem = convention is null
            ? CannotRead(
                header.Location,
                $"the first line has to be '{Magic} {LockVersion} {Naming}…', with snake_case or verbatim"
            )
            : null;

        return convention;
    }

    private static bool IsConflictMarker(LockLine line) =>
        ConflictMarkers.Any(x => line.Text.StartsWith(x, StringComparison.Ordinal));

    /// <summary>The lines of a file. The empty ones that end it are not lines of it.</summary>
    public static IReadOnlyList<LockLine> LinesOf(string path, string text)
    {
        var lines = new List<LockLine>();
        var start = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;

        while (start < text.Length)
        {
            var newLine = text.IndexOf('\n', start);
            var end = newLine < 0 ? text.Length : newLine;
            var length = end > start && text[end - 1] == '\r' ? end - start - 1 : end - start;

            lines.Add(
                new LockLine(
                    text.Substring(start, length),
                    lines.Count + 1,
                    At(path, lines.Count, start, length)
                )
            );

            start = end + 1;
        }

        while (lines.Count > 0 && lines[lines.Count - 1].Text.Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static int StartOfLineAfter(LockLine line, string text)
    {
        var newLine = text.IndexOf('\n', line.Location.TextSpan.Start);

        return newLine < 0 ? text.Length : newLine + 1;
    }

    private static LocationInfo At(string path, int line, int start, int length) =>
        new(
            path,
            new TextSpan(start, length),
            new LinePositionSpan(new LinePosition(line, 0), new LinePosition(line, length))
        );

    private static MigrationLockReading Unreadable(LocationInfo location, string why) =>
        Refused([CannotRead(location, why)]);

    private static MigrationLockReading Refused(IEnumerable<DiagnosticInfo> diagnostics) =>
        new(null, new EquatableArray<DiagnosticInfo>([.. diagnostics]));

    private static DiagnosticInfo CannotRead(LocationInfo location, string why) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            location,
            new EquatableArray<string>([$"{FileName} cannot be read: {why}."])
        );

    private static DiagnosticInfo Newer(LocationInfo location, int needed, int known) =>
        new(
            DiagnosticDescriptors.NewerMigrationLanguage,
            location,
            new EquatableArray<string>([
                needed.ToString(CultureInfo.InvariantCulture),
                known.ToString(CultureInfo.InvariantCulture),
            ])
        );
}
