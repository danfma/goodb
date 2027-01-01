using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What is said of a list that is written where a whole collection is assigned, as <c>x.tags = ["a"]</c> (#434): in a mutation
/// the value is a parameter, and a migration, which takes none, writes one value at a time.
/// </summary>
internal static class ListInText
{
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="open">Where the <c>[</c> is.</param>
    /// <param name="member">The member that the list would be assigned to.</param>
    /// <param name="assignment">The operator.</param>
    /// <param name="isTaken">Whether the parameter could not have a name.</param>
    public static string RefusalInAUnit(
        IReadOnlyList<Token> tokens,
        int open,
        AssignedMember member,
        AssignmentOperator assignment,
        System.Func<string, bool> isTaken
    )
    {
        var name = FreeName.Like(member.Member, isTaken);

        // The schema is not known here: the member may be a Set or a Bag, or no collection.
        return $"a list is not written in the text of a unit: for a collection, declare a parameter of the type of the member, as in '{name}: List<{ItemType(tokens, open)}>', and write '{member.Alias}.{member.Member} {Symbol(assignment)} {name}'";
    }

    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="open">Where the <c>[</c> is.</param>
    /// <param name="member">The member that the list would be assigned to.</param>
    /// <param name="assignment">The operator.</param>
    public static string RefusalInAMigration(
        IReadOnlyList<Token> tokens,
        int open,
        AssignedMember member,
        AssignmentOperator assignment
    )
    {
        var target = $"{member.Alias}.{member.Member}";
        var value = FirstItem(tokens, open);

        // What '+=' adds to is kept, so only the SQL of the database replaces the collection.
        var instead =
            assignment == AssignmentOperator.Replace
                ? $"assign it in a 'sql' block, or add one value in each 'update', as in '{target} += {value}'"
                : $"write one value in each 'update', as in '{target} {Symbol(assignment)} {value}'";

        return $"a list is not written in a migration, which takes no parameter for it either: for a collection, {instead}";
    }

    private static string Symbol(AssignmentOperator assignment) =>
        assignment switch
        {
            AssignmentOperator.Add => "+=",
            AssignmentOperator.Subtract => "-=",
            _ => "=",
        };

    // As it is written, where it is a literal alone. The lexer keeps a text without its quotes.
    private static string FirstItem(IReadOnlyList<Token> tokens, int open)
    {
        var isNegative = tokens[open + 1].Kind == TokenKind.Minus;
        var at = open + (isNegative ? 2 : 1);

        if (
            TypeOf(tokens[at]) is null
            || tokens[at + 1].Kind is not (TokenKind.Comma or TokenKind.RightBracket)
        )
        {
            return "…";
        }

        var value = tokens[at] is { Kind: TokenKind.String } text
            ? $"\"{text.Text}\""
            : tokens[at].Text;

        return isNegative ? $"-{value}" : value;
    }

    private static string ItemType(IReadOnlyList<Token> tokens, int open)
    {
        var types = tokens
            .Skip(open + 1)
            .TakeWhile(x => x.Kind is not (TokenKind.RightBracket or TokenKind.EndOfFile))
            .Where(x => x.Kind is not (TokenKind.Comma or TokenKind.Minus))
            .Select(TypeOf)
            .Distinct()
            .ToList();

        return types.Count == 1 && types[0] is { } type ? type : "…";
    }

    private static string? TypeOf(Token token) =>
        token.Kind switch
        {
            TokenKind.String => "String",
            TokenKind.Number => token.Text.Contains('.') ? "Decimal" : "Int",
            TokenKind.Identifier when token.Text is "true" or "false" => "Bool",
            _ => null,
        };
}
