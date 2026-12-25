using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>A value the statement binds: the C# expression, and the parameters its clause depends on.</summary>
internal sealed record SqlBind(string Value, IReadOnlyList<string> Guards, bool IsList = false)
{
    /// <summary>The method of the parameter writer that binds it.</summary>
    public string Method => IsList ? "WriteList" : "Write";
}

/// <summary>Writes the generated <c>PreparedStatement</c> of a unit.</summary>
internal static class PreparedStatementWriter
{
    private const string Statement = "global::Goodb.Abstractions.Querying.PreparedStatement";
    private const string DialectId = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>
    /// Writes <c>var {variable} = new PreparedStatement(…)</c>. A statement whose text does not depend on the
    /// parameters is one literal per dialect; otherwise the generated code appends fragments fixed here.
    /// </summary>
    public static void Write(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session
    )
    {
        if (IsConditional(statement))
        {
            WriteComposed(writer, variable, statement, binds, session);
        }
        else
        {
            WriteFixed(writer, variable, statement, binds, session);
        }
    }

    /// <summary>Whether the text depends on the parameters, so the generated code composes it.</summary>
    public static bool IsConditional(SqlStatement statement) =>
        DialectRenderers.All[0].Compose(statement, placeholders: true).Any(x => x.Guards.Count > 0);

    private static void WriteFixed(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session
    )
    {
        writer.Line($"var {variable} = new {Statement}(");
        DialectSwitch.WriteStatementArg(writer, "    ", session + ".Dialect", statement, ",");
        writer.Line("    __writer =>").Line("    {");

        for (var i = 0; i < binds.Count; i++)
        {
            writer.Line($"        __writer.{binds[i].Method}({i + 1}, {binds[i].Value});");
        }

        writer.Line("    });");
    }

    private static void WriteComposed(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session
    )
    {
        var dialects = DialectRenderers
            .All.Select(x => (Renderer: x, Fragments: x.Compose(statement, placeholders: false)))
            .ToList();

        var shape = dialects[0].Fragments;
        var order = new List<SqlBind>();

        writer.Line("var __sql = new global::System.Text.StringBuilder();");
        writer.Line("var __p = 0;");
        WritePlaceholderLocal(writer, session);

        if (shape.Any(x => x.ConditionKeyword))
        {
            writer.Line("var __keyword = \" WHERE \";");
        }

        for (var i = 0; i < shape.Count; i++)
        {
            var index = i;
            var fragment = shape[i];
            var text = dialects.Select(x => (x.Renderer, x.Fragments[index].Text)).ToList();
            var guarded = fragment.Guards.Count > 0;

            if (guarded)
            {
                writer.Open($"if ({Condition(fragment.Guards)})");

                if (fragment.ConditionKeyword)
                {
                    writer.Line("__sql.Append(__keyword);");
                    writer.Line("__keyword = \" AND \";");
                }
            }

            foreach (var placeholder in WriteText(writer, text, session))
            {
                order.Add(binds[placeholder - 1]);
            }

            if (!guarded)
            {
                continue;
            }

            writer.Close();

            if (dialects.Any(x => x.Fragments[index].Otherwise.Length > 0))
            {
                var otherwise = dialects
                    .Select(x => (x.Renderer, x.Fragments[index].Otherwise))
                    .ToList();

                writer.Open("else");
                WriteText(writer, otherwise, session);
                writer.Close();
            }
        }

        writer.Open($"var {variable} = new {Statement}(__sql.ToString(), __writer =>");
        writer.Line("var __i = 0;");

        foreach (var bind in order)
        {
            var write = $"__writer.{bind.Method}(++__i, {bind.Value});";

            writer.Line(
                bind.Guards.Count > 0 ? $"if ({Condition(bind.Guards)}) {{ {write} }}" : write
            );
        }

        writer.CloseWith("});");
    }

    // Appends the text of each dialect, numbering the placeholders at run time; returns which binds they are.
    private static List<int> WriteText(
        SourceWriter writer,
        List<(ISqlDialectRenderer Renderer, string Text)> dialects,
        string session
    )
    {
        var split = dialects
            .Select(x => (x.Renderer, Pieces: x.Text.Split(SqlDialectRendererBase.Marker)))
            .ToList();

        var placeholders = new List<int>();

        // Text and bind numbers alternate between the markers.
        for (var i = 0; i < split[0].Pieces.Length; i++)
        {
            if (i % 2 == 1)
            {
                placeholders.Add(
                    int.Parse(split[0].Pieces[i], System.Globalization.CultureInfo.InvariantCulture)
                );

                writer.Line("__sql.Append(__Ph(++__p));");
                continue;
            }

            var index = i;
            var pieces = split.Select(x => (x.Renderer, Text: x.Pieces[index])).ToList();

            if (pieces.All(x => x.Text.Length == 0))
            {
                continue;
            }

            if (pieces.All(x => x.Text == pieces[0].Text))
            {
                writer.Line($"__sql.Append({Literal(pieces[0].Text)});");
                continue;
            }

            writer.Line($"__sql.Append({session}.Dialect switch");
            writer.Line("{");

            foreach (var (renderer, text) in pieces)
            {
                writer.Line($"    {DialectId}.{renderer.EnumMember} => {Literal(text)},");
            }

            writer.Line(Unsupported(session));
            writer.Line("});");
        }

        return placeholders;
    }

    private static void WritePlaceholderLocal(SourceWriter writer, string session)
    {
        writer.Line($"string __Ph(int n) => {session}.Dialect switch");
        writer.Line("{");

        foreach (var renderer in DialectRenderers.All)
        {
            writer.Line(
                $"    {DialectId}.{renderer.EnumMember} => {renderer.DynamicPlaceholderExpr("n")},"
            );
        }

        writer.Line(Unsupported(session));
        writer.Line("};");
    }

    private static string Condition(IReadOnlyList<string> guards) =>
        string.Join(" && ", guards.Select(x => MethodScope.Identifier(x) + " != null"));

    private static string Unsupported(string session) =>
        $"    _ => throw new global::System.NotSupportedException(\"Goodb: no SQL variant for dialect \" + {session}.Dialect + \".\"),";

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);
}
