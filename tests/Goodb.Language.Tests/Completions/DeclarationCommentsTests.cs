using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

public sealed class DeclarationCommentsTests
{
    [Test]
    public async Task The_comment_is_of_the_text_that_is_given()
    {
        var comments = new DeclarationComments();

        await Assert.That(Above(comments, "// one\nentity A { }")).IsEqualTo("one");
        await Assert.That(Above(comments, "// two\nentity A { }")).IsEqualTo("two");
        await Assert.That(Above(comments, "// one\nentity A { }")).IsEqualTo("one");
    }

    // Of the entity 'A', whose name is after a comment of seven characters and 'entity '.
    private static string? Above(DeclarationComments comments, string text)
    {
        var name = new LocationInfo("/sample/a.goql", new TextSpan(14, 1), default);

        return comments.Above(name, text, NamingConvention.SnakeCase);
    }
}
