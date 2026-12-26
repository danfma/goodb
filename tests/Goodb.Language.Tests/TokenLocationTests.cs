using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Language.Tests;

public sealed class TokenLocationTests
{
    [Test]
    [Arguments("a \"one\" b", 0, 7)]
    [Arguments("a \"one\ntwo\" b", 1, 4)]
    [Arguments("a \"one\r\n\r\ntwo\" b", 2, 4)]
    [Arguments("a \"one\\\"\n\" b", 1, 1)]
    [Arguments("a \"one\n", 1, 0)]
    public async Task Token_ends_on_the_line_where_its_text_does(
        string text,
        int line,
        int character
    )
    {
        var token = Lexer.Tokenize(text)[1];
        var location = TokenLocation.Of("app.goql", token);

        await Assert.That(location.LineSpan.Start).IsEqualTo(new LinePosition(0, 2));
        await Assert.That(location.LineSpan.End).IsEqualTo(new LinePosition(line, character));
    }

    [Test]
    public async Task Run_of_tokens_ends_where_the_last_of_them_does()
    {
        var tokens = Lexer.Tokenize("a\n\"one\ntwo\"");
        var location = TokenLocation.Between("app.goql", tokens[0], tokens[1]);

        await Assert.That(location.LineSpan.Start).IsEqualTo(new LinePosition(0, 0));
        await Assert.That(location.LineSpan.End).IsEqualTo(new LinePosition(2, 4));
    }

    [Test]
    public async Task Body_of_a_sql_block_ends_where_its_brace_is()
    {
        var token = Lexer
            .Tokenize("sql {\n  select 1\n}", readsSqlBodies: true)
            .Single(x => x.Kind == TokenKind.SqlBody);

        var location = TokenLocation.Of("0001_a.goml", token);

        await Assert.That(location.LineSpan.Start).IsEqualTo(new LinePosition(0, 5));
        await Assert.That(location.LineSpan.End).IsEqualTo(new LinePosition(2, 0));
    }

    [Test]
    public async Task End_of_the_file_is_one_character_long()
    {
        var tokens = Lexer.Tokenize("a\n");
        var location = TokenLocation.Of("app.goql", tokens[^1]);

        await Assert.That(location.LineSpan.Start).IsEqualTo(new LinePosition(1, 0));
        await Assert.That(location.LineSpan.End).IsEqualTo(new LinePosition(1, 1));
    }
}
