using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Replay;

/// <summary>One line of the lock.</summary>
/// <param name="Name">The name of the migration, without its number.</param>
/// <param name="Hash">The hash its file had when the line was written.</param>
/// <param name="Line">The line of the lock, from one.</param>
/// <param name="Location">Where the line is.</param>
internal sealed record LockEntry(string Name, string Hash, int Line, LocationInfo Location);

/// <summary>
/// <c>migrations.lock</c> as it reads (specs/031): a header and one line per migration, in order. One that has
/// <see cref="Diagnostics"/> cannot be read, and what it holds is not to be relied on.
/// </summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Convention">The naming convention that the migrations were written under.</param>
/// <param name="Entries">The lines that name a migration.</param>
/// <param name="Diagnostics">Why it cannot be read: <c>ORM234</c> or <c>ORM248</c>.</param>
internal sealed record MigrationLock(
    string Path,
    NamingConvention Convention,
    EquatableArray<LockEntry> Entries,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    public const string FileName = "migrations.lock";

    // The version of the lock and of the language of a migration that this reads.
    private const int Version = 1;

    private const string Magic = "goodb-migrations";
    private const string Naming = "naming=";

    private static readonly string[] ConflictMarkers =
    [
        "<<<<<<<",
        "|||||||",
        "=======",
        ">>>>>>>",
    ];

    public static MigrationLock Read(string path, string text)
    {
        var lines = LinesOf(path, text);

        // A conflict makes every other complaint about the file noise.
        if (lines.FirstOrDefault(IsConflictMarker) is { } marker)
        {
            return Unreadable(
                path,
                marker.Location,
                "a Git conflict is left in it; resolve it and run 'goodb migration rebase'"
            );
        }

        var header = lines.Count > 0 ? lines[0] : new Line(string.Empty, 1, At(path, 0, 0, 0));
        var fields = header.Text.Split(' ');

        if (fields.Length > 1 && fields[0] == Magic && NewerVersion(fields[1]) is { } newer)
        {
            return new MigrationLock(
                path,
                default,
                default,
                new EquatableArray<DiagnosticInfo>([Newer(header.Location, newer)])
            );
        }

        if (ConventionOf(fields) is not { } convention)
        {
            return Unreadable(
                path,
                header.Location,
                $"the first line has to be '{Magic} {Version} {Naming}…', with snake_case or verbatim"
            );
        }

        var entries = new List<LockEntry>();
        var diagnostics = new List<DiagnosticInfo>();
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in lines.Skip(1))
        {
            var parts = line.Text.Split(' ');

            if (line.Text.Length == 0)
            {
                diagnostics.Add(CannotRead(line.Location, "an empty line"));
            }
            else if (parts.Length > 1 && NewerVersion(parts[parts.Length - 1]) is { } version)
            {
                diagnostics.Add(Newer(line.Location, version));
            }
            else if (!IsEntry(parts))
            {
                diagnostics.Add(
                    CannotRead(line.Location, $"a line is 'name {MigrationHash.Prefix}… {Version}'")
                );
            }
            else if (!names.Add(parts[0]))
            {
                diagnostics.Add(CannotRead(line.Location, $"'{parts[0]}' is listed twice"));
            }
            else
            {
                entries.Add(new LockEntry(parts[0], parts[1], line.Number, line.Location));
            }
        }

        return new MigrationLock(
            path,
            convention,
            new EquatableArray<LockEntry>([.. entries]),
            new EquatableArray<DiagnosticInfo>([.. diagnostics])
        );
    }

    /// <summary>Where a line added after the last one would be.</summary>
    public LocationInfo End =>
        At(Path, Entries.Count == 0 ? 1 : Entries[Entries.Count - 1].Line, 0, 0);

    public static bool IsMigrationName(string name) =>
        name.Length > 0 && name.All(x => x is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    private static bool IsEntry(string[] parts) =>
        parts.Length == 3
        && IsMigrationName(parts[0])
        && IsHash(parts[1])
        && parts[2] == Version.ToString(CultureInfo.InvariantCulture);

    private static bool IsHash(string text) =>
        text.Length == MigrationHash.Prefix.Length + MigrationHash.Digits
        && text.StartsWith(MigrationHash.Prefix, StringComparison.Ordinal)
        && text.Skip(MigrationHash.Prefix.Length)
            .All(x => x is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static int? NewerVersion(string field) =>
        int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
        && version > Version
            ? version
            : null;

    private static NamingConvention? ConventionOf(string[] fields)
    {
        if (
            fields.Length != 3
            || fields[0] != Magic
            || fields[1] != Version.ToString(CultureInfo.InvariantCulture)
        )
        {
            return null;
        }

        return fields[2] switch
        {
            Naming + "snake_case" => NamingConvention.SnakeCase,
            Naming + "verbatim" => NamingConvention.Verbatim,
            _ => null,
        };
    }

    private static bool IsConflictMarker(Line line) =>
        ConflictMarkers.Any(x => line.Text.StartsWith(x, StringComparison.Ordinal));

    // Without the line ends; the empty lines that end the file are not lines of it.
    private static List<Line> LinesOf(string path, string text)
    {
        var lines = new List<Line>();
        var start = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;

        while (start < text.Length)
        {
            var newLine = text.IndexOf('\n', start);
            var end = newLine < 0 ? text.Length : newLine;
            var length = end > start && text[end - 1] == '\r' ? end - start - 1 : end - start;

            lines.Add(
                new Line(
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

    private static LocationInfo At(string path, int line, int start, int length) =>
        new(
            path,
            new TextSpan(start, length),
            new LinePositionSpan(new LinePosition(line, 0), new LinePosition(line, length))
        );

    private static MigrationLock Unreadable(string path, LocationInfo location, string why) =>
        new(path, default, default, new EquatableArray<DiagnosticInfo>([CannotRead(location, why)]));

    private static DiagnosticInfo CannotRead(LocationInfo location, string why) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            location,
            new EquatableArray<string>([$"{FileName} cannot be read: {why}."])
        );

    private static DiagnosticInfo Newer(LocationInfo location, int version) =>
        new(
            DiagnosticDescriptors.NewerMigrationLanguage,
            location,
            new EquatableArray<string>(
                [
                    version.ToString(CultureInfo.InvariantCulture),
                    Version.ToString(CultureInfo.InvariantCulture),
                ]
            )
        );

    private sealed record Line(string Text, int Number, LocationInfo Location);
}
