using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// The front end has no Roslyn, so it has its own copy of what C# takes as a name. The source is linked into this
// project and held against SyntaxFacts.
public sealed class CSharpLexicalRulesTests
{
    private static readonly char[] Characters = Enumerable
        .Range(char.MinValue, char.MaxValue + 1)
        .Select(x => (char)x)
        .ToArray();

    [Test]
    public async Task Says_of_every_character_what_roslyn_says()
    {
        var different = Characters.Where(x =>
            CSharpLexicalRules.IsNewLine(x) != SyntaxFacts.IsNewLine(x)
            || CSharpLexicalRules.IsIdentifierStartCharacter(x)
                != SyntaxFacts.IsIdentifierStartCharacter(x)
            || CSharpLexicalRules.IsIdentifierPartCharacter(x)
                != SyntaxFacts.IsIdentifierPartCharacter(x)
        );

        await Assert.That(string.Join(",", different.Select(x => (int)x))).IsEmpty();
    }

    [Test]
    public async Task Keeps_the_words_roslyn_keeps()
    {
        var reserved = SyntaxFacts.GetReservedKeywordKinds().Select(SyntaxFacts.GetText).ToList();
        var ours = CSharpLexicalRules.ReservedKeywords;

        await Assert.That(reserved).IsNotEmpty();
        await Assert.That(string.Join(",", ours.Except(reserved))).IsEmpty();
        await Assert.That(string.Join(",", reserved.Except(ours))).IsEmpty();
    }

    // A contextual keyword is a name in C#, and is still escaped where a signature could read it as the word.
    [Test]
    public async Task Knows_the_contextual_words_roslyn_knows()
    {
        var contextual = SyntaxFacts
            .GetContextualKeywordKinds()
            .Select(SyntaxFacts.GetText)
            .ToList();

        var ours = CSharpLexicalRules.ContextualKeywords;

        await Assert.That(contextual).IsNotEmpty();
        await Assert.That(string.Join(",", ours.Except(contextual))).IsEmpty();
        await Assert.That(string.Join(",", contextual.Except(ours))).IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("_")]
    [Arguments("_1")]
    [Arguments("1a")]
    [Arguments("a-b")]
    [Arguments("class")]
    [Arguments("Ação")]
    public async Task Takes_the_names_roslyn_takes(string name)
    {
        await Assert
            .That(CSharpLexicalRules.IsIdentifier(name))
            .IsEqualTo(SyntaxFacts.IsValidIdentifier(name));
    }
}
