using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Files;

/// <summary>The text of <c>migrations.lock</c> as it is written (specs/031, "Files, numbers, lock").</summary>
internal static class LockText
{
    /// <summary>
    /// The text with the line of one more migration at its end, after the header when there is no lock yet. The lines
    /// it has, and the way they end, stay.
    /// </summary>
    public static string WithLine(
        string? text,
        NamingConvention convention,
        MigrationName name,
        string migration
    )
    {
        var newLine = NewLineOf(text);

        var before = text?.TrimEnd('\r', '\n') ?? MigrationLock.HeaderFor(convention);

        var line = Line(name, MigrationHash.Of(migration), MigrationLanguageVersion.Current);

        return before + newLine + line + newLine;
    }

    /// <summary>How the lines of that lock end; with a line feed when there is none yet.</summary>
    public static string NewLineOf(string? text) =>
        text?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";

    /// <summary>The whole text of a lock: its header and those lines, in their order.</summary>
    public static string Of(
        NamingConvention convention,
        IEnumerable<string> lines,
        string newLine
    ) => string.Concat(lines.Prepend(MigrationLock.HeaderFor(convention)).Select(x => x + newLine));

    /// <summary>The line of one migration, without its end.</summary>
    public static string Line(
        MigrationName name,
        MigrationHash hash,
        MigrationLanguageVersion version
    ) => $"{name} {hash} {version}";
}
