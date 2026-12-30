using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What a member said after its type before annotations (028): its block, or the modifiers removed in 012.</summary>
internal sealed record RemovedBlock(IReadOnlyList<RemovedStatement> Statements)
{
    public string? Column => Statements.Select(x => x.Column).FirstOrDefault(x => x is not null);

    /// <summary>
    /// What the block declared, for the rest of the schema to mean the same. One that is not well formed is left out: the
    /// block is one diagnostic, and what is wrong with the arguments is said once the new form is written.
    /// </summary>
    public IEnumerable<ConstraintModel> Constraints() =>
        Statements
            .Select(x => x.AsAnnotation)
            .OfType<ConstraintModel>()
            .Where(x => ConstraintShape.Expected(x) is null);

    /// <summary>
    /// The block with no annotation written for what <paramref name="member"/> does not take. What it declares stays,
    /// to be judged as if the new form had been written.
    /// </summary>
    public RemovedBlock HeldTo(PropertyModel member, ConstraintAcceptance takes) =>
        new([
            .. Statements.Select(x =>
                x.Refusal is null
                && !IsKeyOfTheEntity(x)
                && x.AsAnnotation is { } constraint
                && !takes(constraint, member)
                    ? x.Refused($"as the type '{member.DslType}' does not take '@{x.Name}' so")
                    : x
            ),
        ]);

    /// <summary>The block with no annotation written for what the entity does not take.</summary>
    public RemovedBlock HeldTo(System.Func<ConstraintModel, bool> takes) =>
        new([.. Statements.Select(x => x.HeldTo(takes))]);

    /// <summary>The statements that belong to the entity: a key with <c>on (…)</c>.</summary>
    public IReadOnlyList<RemovedStatement> OfTheEntity() => [.. Statements.Where(IsKeyOfTheEntity)];

    /// <summary>The statements that stay with the member.</summary>
    public RemovedBlock OfTheMember() => new([.. Statements.Where(x => !IsKeyOfTheEntity(x))]);

    /// <summary>Reads a removed <c>{ constraint …; }</c> block (028) starting at its opening <c>{</c>.</summary>
    public static RemovedBlock Read(TokenStream tokens)
    {
        tokens.Advance(); // '{'
        var statements = new List<RemovedStatement>();

        while (tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            if (RemovedStatement.StartsAt(tokens))
            {
                if (RemovedStatement.Read(tokens) is { } statement)
                {
                    statements.Add(statement);
                }
            }
            else
            {
                tokens.Error(
                    $"unexpected '{TokenStream.Describe(tokens.Current)}'; a member ends in a new line or ';'"
                );

                tokens.Advance();
                tokens.SkipStatement();
            }
        }

        tokens.Expect(TokenKind.RightBrace, "'}' to close the block");

        return new RemovedBlock(statements);
    }

    private static bool IsKeyOfTheEntity(RemovedStatement statement) =>
        statement.Constraint
            is { Kind: ConstraintKind.Primary or ConstraintKind.Unique, Targets.Count: > 0 };
}
