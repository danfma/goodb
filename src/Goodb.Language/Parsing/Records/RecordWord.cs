using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Records;

/// <summary>
/// The word that declares a record (055). <c>struct</c>, which the design had before it was released, is read as it, so
/// that what follows is judged, and reported.
/// </summary>
internal static class RecordWord
{
    public const string Record = "record";

    private const string Former = "struct";

    public static bool StartsAt(TokenStream tokens) =>
        tokens.IsKeyword(Record) || tokens.IsKeyword(Former);

    public static bool Is(string word) => word is Record or Former;

    /// <summary>Takes the word, which <see cref="StartsAt"/> found.</summary>
    public static Token Take(TokenStream tokens)
    {
        if (tokens.IsKeyword(Former))
        {
            tokens.Report(DiagnosticDescriptors.StructIsRecord, tokens.LocationOf(tokens.Current));
        }

        return tokens.Advance();
    }
}
