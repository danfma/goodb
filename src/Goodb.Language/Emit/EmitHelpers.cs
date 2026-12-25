using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Maps GoodbQL v1 value types to their build-time-known CLR types (spec FR-036).</summary>
internal static class TypeMap
{
    // Feature 012: PascalCase value-type vocabulary (cross-language friendly; not literal .NET type
    // names — Int/Long/Float are PascalCased C# keywords, Uuid is DB-neutral). The old lowercase
    // aliases (str/int/uuid/…) were removed (MAJOR clean break); a lowercase type now surfaces as
    // ORM003. Array<T> (e.g. Array<Byte>) and spatial types (Geometry/Point/…) are planned follow-ups.
    private static readonly Dictionary<string, string> Map = new(System.StringComparer.Ordinal)
    {
        ["String"] = "string",
        ["Char"] = "char",
        ["Byte"] = "byte",
        ["Short"] = "short",
        ["Int"] = "int",
        ["Long"] = "long",
        ["Float"] = "float",
        ["Double"] = "double",
        ["Decimal"] = "decimal",
        ["Bool"] = "bool",
        ["Uuid"] = "global::System.Guid",
        ["DateTime"] = "global::System.DateTime",
        ["LocalDateTime"] = "global::System.DateTime",
        ["Date"] = "global::System.DateOnly",
        ["Time"] = "global::System.TimeOnly",
        ["Json"] = "string",
        ["JsonText"] = "string",
    };

    /// <summary>Attempts to map a GoodbQL value type to a CLR type.</summary>
    public static bool TryMap(string dslType, out string clrType) =>
        Map.TryGetValue(dslType, out clrType!);

    // GoodbQL value type → SQL column type is now per-dialect (005 D6); each
    // Ir.Dialects.ISqlDialectRenderer.TypeName owns its mapping. The DDL IR carries the GoodbQL type.
}

/// <summary>Deterministic naming helpers (ordinal, culture-invariant) for generated code (research §5).</summary>
internal static class Naming
{
    /// <summary>Converts a GoodbQL identifier (e.g. <c>created_at</c>) to PascalCase (<c>CreatedAt</c>).</summary>
    public static string ToPascalCase(string name)
    {
        var sb = new StringBuilder(name.Length);
        var capitalizeNext = true;
        foreach (var c in name)
        {
            if (c is '_' or '-' or ' ')
            {
                capitalizeNext = true;
                continue;
            }

            sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
            capitalizeNext = false;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Computes the generated namespace as <c>PascalCaseEachPart(rootNamespace + folders + module)</c>
    /// (FR-046), where folders are the schema file's directory relative to the project (e.g.
    /// <c>schema/app.goql</c> in <c>Goodb.Sample.Quickstart</c> → <c>Goodb.Sample.Quickstart.Schema.App</c>).
    /// Falls back gracefully when the project's root namespace or directory is unknown.
    /// </summary>
    public static string ComputeNamespace(
        string? rootNamespace,
        string? projectDir,
        string filePath,
        string moduleName
    )
    {
        var parts = new List<string>();

        if (!string.IsNullOrEmpty(rootNamespace))
        {
            parts.AddRange(rootNamespace!.Split('.'));
        }

        var dir = Path.GetDirectoryName(filePath) ?? string.Empty;
        if (
            !string.IsNullOrEmpty(projectDir)
            && dir.StartsWith(projectDir!.TrimEnd('/', '\\'), StringComparison.Ordinal)
        )
        {
            dir = dir.Substring(projectDir!.TrimEnd('/', '\\').Length);
        }

        parts.AddRange(dir.Split('/', '\\'));
        parts.Add(moduleName);

        // A dot in a folder name separates two parts, as it always has.
        return string.Join(
            ".",
            parts
                .SelectMany(x => ToPascalCase(x).Split('.'))
                .Where(x => x.Length > 0)
                .Select(ToIdentifier)
        );
    }

    // As MSBuild names a folder in C#: what no identifier can hold becomes '_', and one that cannot start with its
    // first character starts with '_'.
    private static string ToIdentifier(string part)
    {
        var name = new StringBuilder(part.Length + 1);

        if (!SyntaxFacts.IsIdentifierStartCharacter(part[0]))
        {
            name.Append('_');
        }

        foreach (var c in part)
        {
            name.Append(SyntaxFacts.IsIdentifierPartCharacter(c) ? c : '_');
        }

        // The start is not doubled where the first character became '_' itself.
        return name.Length > part.Length && !SyntaxFacts.IsIdentifierPartCharacter(part[0])
            ? name.ToString(1, name.Length - 1)
            : name.ToString();
    }
}

/// <summary>Minimal indentation-aware writer that always emits <c>\n</c> newlines (determinism).</summary>
internal sealed class SourceWriter
{
    private readonly StringBuilder _sb = new();
    private int _indent;

    public SourceWriter Open(string line)
    {
        Line(line);
        Line("{");
        _indent++;
        return this;
    }

    public SourceWriter Close() => CloseWith("}");

    /// <summary>Closes a block whose last line is more than a brace.</summary>
    public SourceWriter CloseWith(string line)
    {
        _indent--;
        Line(line);
        return this;
    }

    public SourceWriter Line(string text = "")
    {
        if (text.Length > 0)
        {
            // A text with a line break keeps every line inside the indentation of its raw string.
            var indent = new string(' ', _indent * 4);
            _sb.Append(indent).Append(text.Replace("\n", "\n" + indent));
        }

        _sb.Append('\n');
        return this;
    }

    /// <summary>
    /// Emits <paramref name="content"/> (one line of SQL) as a C# multi-line raw string literal — an opening
    /// fence line, the content line, and a closing fence line followed by <paramref name="trailing"/> — all
    /// sharing <paramref name="indent"/> so the raw-string dedent yields the content verbatim (004 FR-001).
    /// A single-line raw string can't end with <c>"</c> (our SQL ends with a quoted identifier), so the
    /// multi-line form is used. The fence length adapts to the content's longest quote run (FR-003); the
    /// literal is non-interpolated, so <c>$n</c> placeholders and braces are preserved verbatim (FR-004).
    /// </summary>
    public SourceWriter RawArg(string indent, string content, string trailing)
    {
        var fence = new string('"', RawFence(content));
        Line(indent + fence);
        Content(indent, content);
        Line(indent + fence + trailing);
        return this;
    }

    /// <summary>
    /// Writes the content of a raw string literal, which may hold line breaks: each of its lines takes the
    /// indentation of the fences, which C# removes again.
    /// </summary>
    public SourceWriter Content(string indent, string content)
    {
        var margin = new string(' ', _indent * 4) + indent;
        var text = new StringBuilder(margin);

        for (var i = 0; i < content.Length; i++)
        {
            text.Append(content[i]);

            if (
                SyntaxFacts.IsNewLine(content[i])
                && !(content[i] == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
            )
            {
                text.Append(margin);
            }
        }

        _sb.Append(text).Append('\n');
        return this;
    }

    // The fence must be longer than the longest run of '"' in the content; never shorter than 3.
    private static int RawFence(string content)
    {
        var max = 0;
        var current = 0;
        foreach (var c in content)
        {
            if (c == '"')
            {
                current++;
                if (current > max)
                {
                    max = current;
                }
            }
            else
            {
                current = 0;
            }
        }

        return System.Math.Max(3, max + 1);
    }

    public override string ToString() => _sb.ToString();
}
