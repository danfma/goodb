using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Schema;

/// <summary>One <c>.goql</c> file as the snapshot carries it.</summary>
/// <param name="Path">Where it is in the project, with <c>/</c>.</param>
/// <param name="Text">Its text.</param>
/// <param name="NamingConvention"><c>snake_case</c> or <c>verbatim</c>.</param>
internal readonly record struct SchemaSourceFile(string Path, string Text, string NamingConvention);

/// <summary>
/// Writes the text of the schema files into the snapshot (specs/031, piece E). Each value is a literal, so that a program
/// that never migrates does no work for it at startup.
/// </summary>
internal static class SchemaSourceEmitter
{
    private const string Source = "global::Goodb.Abstractions.Migrations.SchemaSource";

    private const string Extension = "global::Goodb.Abstractions.Migrations.ExtensionSnapshot";

    /// <summary>The initializer of the snapshot, to follow its constructor; empty without a file.</summary>
    public static string Initializer(
        IReadOnlyList<SchemaSourceFile> files,
        IReadOnlyList<DatabaseExtension> extensions
    )
    {
        if (files.Count == 0 && extensions.Count == 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder();

        text.AppendLine();
        text.AppendLine("        {");

        if (files.Count > 0)
        {
            AppendSources(text, files);
        }

        if (extensions.Count > 0)
        {
            AppendExtensions(text, extensions);
        }

        text.Append("        }");

        return text.ToString();
    }

    private static void AppendSources(StringBuilder text, IReadOnlyList<SchemaSourceFile> files)
    {
        // Roslyn does not guarantee the order of the files, and the output must not depend on it.
        var ordered = files
            .OrderBy(x => x.Path, System.StringComparer.Ordinal)
            .ThenBy(x => x.Text, System.StringComparer.Ordinal);

        text.AppendLine($"            Sources = new {Source}[]");
        text.AppendLine("            {");

        foreach (var file in ordered)
        {
            text.AppendLine(
                $"                new({Literal(file.Path)}, {Literal(file.Text)}, {Literal(file.NamingConvention)}),"
            );
        }

        text.AppendLine("            },");
    }

    private static void AppendExtensions(
        StringBuilder text,
        IReadOnlyList<DatabaseExtension> extensions
    )
    {
        text.AppendLine($"            Extensions = new {Extension}[]");
        text.AppendLine("            {");

        foreach (var extension in extensions)
        {
            text.AppendLine(
                $"                new({Literal(extension.Name)}, {Literal(extension.Schema)}),"
            );
        }

        text.AppendLine("            },");
    }

    // Escapes what a text may hold: quotes, line breaks and a surrogate without its pair.
    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);
}
