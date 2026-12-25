using System;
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
        var newLine = text?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";

        var before =
            text?.TrimEnd('\r', '\n')
            ?? $"goodb-migrations 1 naming={NamingConventions.Written(convention)}";

        var line = Line(name, MigrationHash.Of(migration), MigrationLanguageVersion.Current);

        return before + newLine + line + newLine;
    }

    private static string Line(
        MigrationName name,
        MigrationHash hash,
        MigrationLanguageVersion version
    ) => $"{name} {hash} {version}";
}
