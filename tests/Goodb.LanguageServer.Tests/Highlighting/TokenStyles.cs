using System.Text.Json.Nodes;
using Goodb.LanguageServer.Requests.SemanticTokens;

namespace Goodb.LanguageServer.Tests.Highlighting;

/// <summary>The style that the rules of the Zed extension give a token.</summary>
internal sealed class TokenStyles
{
    private readonly IReadOnlyList<Rule> _rules;

    private TokenStyles(IReadOnlyList<Rule> rules) => _rules = rules;

    /// <returns>
    /// The first style of the first rule that matches, which is what a theme that has it shows; <see langword="null"/>
    /// when no rule matches.
    /// </returns>
    public string? Of(TokenClass token)
    {
        var type = TokenLegend.Types[token.Type];
        var modifiers = TokenLegend
            .Modifiers.Where((_, i) => (token.Modifiers & (1 << i)) != 0)
            .ToList();

        return _rules
            .FirstOrDefault(x => x.Type == type && x.Modifiers.All(modifiers.Contains))
            ?.Style;
    }

    public static TokenStyles Read(string path) =>
        new([
            .. JsonNode
                .Parse(File.ReadAllText(path))!
                .AsArray()
                .Select(x => new Rule(
                    x!["token_type"]!.GetValue<string>(),
                    [.. x["token_modifiers"]?.AsArray().Select(m => m!.GetValue<string>()) ?? []],
                    x["style"]![0]!.GetValue<string>()
                )),
        ]);

    private sealed record Rule(string Type, IReadOnlyList<string> Modifiers, string Style);
}
