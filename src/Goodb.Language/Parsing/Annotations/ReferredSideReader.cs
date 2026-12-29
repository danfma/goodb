using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Reads <c>-> Entity(a, b)</c>, which follows the parentheses of <c>@foreign_key</c> (076).</summary>
internal static class ReferredSideReader
{
    /// <summary>The target of the key, or null once what is wrong with it is said.</summary>
    public static ReferredSide? Read(TokenStream tokens)
    {
        if (!tokens.Expect(TokenKind.Arrow, "'-> Entity' after '@foreign_key(…)'"))
        {
            return null;
        }

        if (tokens.IsAtCursor)
        {
            tokens.Advance();
            tokens.Asked?.Takes(new ExpectedForeignKeyTarget());

            return null;
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected the name of an entity after '->'");

            return null;
        }

        // What is written after 'module.' is asked for like the name itself.
        if (tokens.Peek.Kind == TokenKind.Dot && tokens.PeekAt(2).Kind == TokenKind.Cursor)
        {
            var module = tokens.Advance().Text;
            tokens.Advance();
            tokens.Advance();
            tokens.Asked?.Takes(new ExpectedForeignKeyTarget { Module = module });

            return null;
        }

        var written = tokens.AdvanceTypeName();
        tokens.Said?.Type(written);
        var name = QualifiedTypeName.Parse(written.Text);
        var location = tokens.LocationOf(written);
        var members = new List<ForeignKeyName>();

        if (tokens.Current.Kind == TokenKind.LeftParen && !ReadMembers(tokens, written, members))
        {
            return null;
        }

        return new ReferredSide(
            name.Name,
            name.Module,
            location,
            new EquatableArray<ForeignKeyName>([.. members])
        );
    }

    private static bool ReadMembers(TokenStream tokens, Token target, List<ForeignKeyName> members)
    {
        var opened = tokens.Position;
        tokens.Advance();

        while (true)
        {
            if (tokens.IsAtCursor)
            {
                tokens.Advance();

                tokens.Asked?.Takes(
                    new ExpectedForeignKeyColumn(target.Text, [.. members.Select(x => x.Name)])
                );

                tokens.SkipPastClosingParenthesis(opened);

                return false;
            }

            if (ReadName(tokens) is not { } member)
            {
                tokens.SkipPastClosingParenthesis(opened);

                return false;
            }

            tokens.Said?.MemberOf(target.Text, member.Location, member.Name);
            members.Add(member);

            if (!tokens.Accept(TokenKind.Comma))
            {
                break;
            }
        }

        if (tokens.Expect(TokenKind.RightParen, $"')' to close the columns of '{target.Text}'"))
        {
            return true;
        }

        tokens.SkipPastClosingParenthesis(opened);

        return false;
    }

    // A member, or 'reference.part' (040).
    private static ForeignKeyName? ReadName(TokenStream tokens)
    {
        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected the name of a member");

            return null;
        }

        var first = tokens.Advance();
        var name = first.Text;

        while (tokens.Accept(TokenKind.Dot))
        {
            if (tokens.Current.Kind != TokenKind.Identifier)
            {
                tokens.Error("expected a member name after '.'");

                return null;
            }

            name = PartName.Of(name, tokens.Advance().Text);
        }

        return new ForeignKeyName(name, tokens.LocationOf(first));
    }
}
