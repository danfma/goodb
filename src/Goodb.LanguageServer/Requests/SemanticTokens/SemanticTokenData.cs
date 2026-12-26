using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Requests.SemanticTokens;

/// <summary>The tokens of a document as LSP writes them: five numbers each, placed after the one before.</summary>
internal static class SemanticTokenData
{
    public static int[] Of(AnalyzedSource source, PositionEncoding encoding)
    {
        var data = new List<int>();
        var (line, character, end) = (0, 0, 0);

        foreach (var name in source.Names.Of(source.Path))
        {
            var span = name.Location.TextSpan;

            // Names do not overlap, and LSP does not take tokens that do.
            if (TokenLegend.ClassOf(name.Kind) is not { } token || span.Start < end)
            {
                continue;
            }

            var range = source.Document.Text.RangeOf(span.Start, span.Length, encoding);

            // A token stands on one line.
            if (range.Start.Line != range.End.Line)
            {
                continue;
            }

            var isSameLine = range.Start.Line == line;
            data.Add(range.Start.Line - line);
            data.Add(range.Start.Character - (isSameLine ? character : 0));
            data.Add(range.End.Character - range.Start.Character);
            data.Add(token.Type);
            data.Add(token.Modifiers);
            (line, character, end) = (range.Start.Line, range.Start.Character, span.End);
        }

        return [.. data];
    }
}
