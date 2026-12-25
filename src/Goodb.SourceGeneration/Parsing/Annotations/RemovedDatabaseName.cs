namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>The <c>db("…")</c> of before annotations (028).</summary>
/// <param name="Names">The quoted names, empty ones left out.</param>
/// <param name="Location">Where <c>db</c> stands.</param>
internal sealed record RemovedDatabaseName(
    IReadOnlyList<string> Names,
    Diagnostics.LocationInfo Location
)
{
    /// <summary>Reads <c>db(…)</c> when it comes next, of at most <paramref name="most"/> names.</summary>
    public static RemovedDatabaseName? Read(TokenStream tokens, int most)
    {
        if (!tokens.IsKeyword("db") || tokens.Peek.Kind != TokenKind.LeftParen)
        {
            return null;
        }

        var location = tokens.LocationOf(tokens.Advance());
        var names = new List<string>();
        tokens.Advance(); // '('

        while (tokens.Current.Kind == TokenKind.String && names.Count < most)
        {
            names.Add(tokens.Advance().Text);
            tokens.Accept(TokenKind.Comma);
        }

        tokens.Expect(TokenKind.RightParen, "')' to close db(\"…\")");
        names.RemoveAll(string.IsNullOrEmpty);

        return new RemovedDatabaseName(names, location);
    }
}
