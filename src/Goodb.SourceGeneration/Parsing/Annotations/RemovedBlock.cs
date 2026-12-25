using System.Linq;
using Goodb.SourceGeneration.Schema;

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
            .Select(x => x.Constraint)
            .OfType<ConstraintModel>()
            .Where(x => ConstraintArguments.ShapeProblem(x) is null);

    /// <summary>The statements that belong to the entity: a key with <c>on (…)</c>.</summary>
    public IReadOnlyList<RemovedStatement> OfTheEntity() => [.. Statements.Where(IsKeyOfTheEntity)];

    /// <summary>The statements that stay with the member.</summary>
    public RemovedBlock OfTheMember() => new([.. Statements.Where(x => !IsKeyOfTheEntity(x))]);

    private static bool IsKeyOfTheEntity(RemovedStatement statement) =>
        statement.Constraint
            is { Kind: ConstraintKind.Primary or ConstraintKind.Unique, Targets.Count: > 0 };
}
