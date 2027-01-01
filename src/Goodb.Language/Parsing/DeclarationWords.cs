using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.TypeExtensions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The one table of the words that begin a declaration of a <c>.goql</c> file (090), and what has to follow one. Those of a
/// migration are in <see cref="Migrations.MigrationWords"/>.
/// </summary>
internal static class DeclarationWords
{
    private const string Stream = "stream";
    private const string Query = "query";
    private const string Mutation = "mutation";

    private static readonly Dictionary<string, DeclarationWord> Words = new DeclarationWord[]
    {
        new("module") { IsOfTheFile = true },
        new("entity") { HasMembers = true },
        new("abstract") { HasMembers = true },
        new("external") { HasMembers = true },
        new("trait") { HasMembers = true, NeedsName = true },
        new(RecordWord.Record) { HasMembers = true, NeedsName = true },
        new(RecordWord.Former) { HasMembers = true, NeedsName = true },
        new("view") { NeedsName = true },
        new("scalar"),
        new("alias") { NeedsName = true },
        new("function") { NeedsName = true },
        new("session") { NeedsName = true },
        new(Query) { IsOfUnits = true },
        new(Mutation) { IsOfUnits = true },
        new("command") { IsOfUnits = true, IsForRecovery = true },
        new("group") { IsOfUnits = true },
    }.ToDictionary(x => x.Text, System.StringComparer.Ordinal);

    /// <summary>Whether <paramref name="text"/> is a word of the table.</summary>
    public static bool Has(string text) => Words.ContainsKey(text);

    /// <summary>The word that <paramref name="token"/> is, or <see langword="null"/>.</summary>
    public static DeclarationWord? Of(Token token) =>
        token.Kind == TokenKind.Identifier && Words.TryGetValue(token.Text, out var word)
            ? word
            : null;

    /// <summary>
    /// Whether a declaration is written at <paramref name="index"/>: its word, and what it declares on the same line.
    /// </summary>
    public static bool Starts(IReadOnlyList<Token> tokens, int index)
    {
        var first = At(tokens, index);
        var second = At(tokens, index + 1);

        if (ItemEnd.IsNewLine(first, second))
        {
            return false;
        }

        return StartsExtension(tokens, index)
            || (second.Kind == TokenKind.Identifier && Of(first) is { IsForRecovery: false })
            || StartsStream(first, second);
    }

    /// <summary>
    /// Whether a declaration may be written at <paramref name="index"/>, outside the braces of a unit that has an error.
    /// The word is enough, unless it names a parameter or a unit.
    /// </summary>
    public static bool MayStart(IReadOnlyList<Token> tokens, int index)
    {
        var first = At(tokens, index);
        var second = At(tokens, index + 1);

        if (StartsExtension(tokens, index) || StartsStream(first, second))
        {
            return true;
        }

        return Of(first) is { IsOfTheFile: false } word
            && (
                word.NeedsName
                    ? second.Kind == TokenKind.Identifier
                    : second.Kind is not (TokenKind.Colon or TokenKind.LeftParen)
            );
    }

    /// <summary>
    /// Whether the whole header of a unit is written at <paramref name="index"/>, which inside braces says that the unit
    /// before it lacks its <c>}</c>.
    /// </summary>
    public static bool StartsHeaderOfUnit(IReadOnlyList<Token> tokens, int index)
    {
        var word = StartsStream(At(tokens, index), At(tokens, index + 1)) ? index + 1 : index;

        return At(tokens, word) is { Kind: TokenKind.Identifier, Text: Query or Mutation }
            && At(tokens, word + 1).Kind == TokenKind.Identifier
            && At(tokens, word + 2).Kind == TokenKind.LeftParen;
    }

    /// <summary>Whether <paramref name="first"/> begins a unit or a group, whatever is after it.</summary>
    public static bool StartsUnit(Token first, Token second) =>
        Of(first) is { IsOfUnits: true } || StartsStream(first, second);

    // 'stream' is a word before 'query' alone, and is read before 'mutation' to be refused there (081).
    private static bool StartsStream(Token first, Token second) =>
        first is { Kind: TokenKind.Identifier, Text: Stream }
        && second is { Kind: TokenKind.Identifier, Text: Query or Mutation };

    private static bool StartsExtension(IReadOnlyList<Token> tokens, int index)
    {
        var first = At(tokens, index);
        var second = At(tokens, index + 1);
        var third = At(tokens, index + 2);

        return ExtensionWord.Starts(first, second, third)
            || TypeExtensionSyntax.Starts(first, second, third);
    }

    // The last token is the end of the file, which starts and follows nothing.
    private static Token At(IReadOnlyList<Token> tokens, int index) =>
        tokens[System.Math.Min(index, tokens.Count - 1)];
}
