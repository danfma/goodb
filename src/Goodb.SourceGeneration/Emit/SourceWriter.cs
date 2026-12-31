using System.Text;
using Goodb.SourceGeneration.Ir.Dialects;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Minimal indentation-aware writer that always emits <c>\n</c> newlines (determinism).</summary>
internal sealed class SourceWriter
{
    private readonly StringBuilder _sb = new();
    private int _indent;
    private int _locals;

    /// <summary>Where the SQL goes that is written here; none in what has no SQL.</summary>
    public SqlTexts? Texts { get; init; }

    /// <summary>What the texts of <see cref="Texts"/> are named for: the unit, or what a binding does.</summary>
    public string Unit { get; set; } = "";

    /// <summary>The databases that the SQL written here is for (077).</summary>
    public TargetDatabase Database => Texts?.Database ?? TargetDatabase.Every;

    /// <summary>One renderer for each of these databases.</summary>
    public IReadOnlyList<ISqlDialectRenderer> Renderers => DialectRenderers.Of(Database);

    /// <summary>A name for a local that nothing else written here has.</summary>
    public string Local(string prefix) =>
        prefix + (_locals++).ToString(System.Globalization.CultureInfo.InvariantCulture);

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
