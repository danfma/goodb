using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What is said of a list that a mutation writes where it assigns a collection, as <c>x.tags = ["a"]</c> (#434): the value
/// is a parameter.
/// </summary>
internal static class ListInText
{
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="open">Where the <c>[</c> is.</param>
    /// <param name="assignedTo">The member that the list would be assigned to.</param>
    /// <param name="parameters">The names of the parameters of the unit.</param>
    /// <returns>The message, or null where no whole collection is assigned.</returns>
    public static string? Refusal(
        IReadOnlyList<Token> tokens,
        int open,
        AssignedMember? assignedTo,
        ICollection<string> parameters
    )
    {
        if (assignedTo is not { WholeBy: { } assignment } member)
        {
            return null;
        }

        var name = FreeName.Like(member.Member, x => x == member.Alias || parameters.Contains(x));

        // The schema is not known here: the member may be a Set or a Bag, or no collection.
        return $"a list is not written in the text of a unit: for a collection, declare a parameter of the type of the member, as in '{name}: List<{ItemType(tokens, open)}>', and write '{member.Alias}.{member.Member} {Symbol(assignment)} {name}'";
    }

    private static string Symbol(AssignmentOperator assignment) =>
        assignment switch
        {
            AssignmentOperator.Add => "+=",
            AssignmentOperator.Subtract => "-=",
            _ => "=",
        };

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
