using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What a member said after its type before annotations (028): its block, or the modifiers removed in 012.</summary>
internal sealed record RemovedBlock(IReadOnlyList<RemovedStatement> Statements)
{
    public string? Column => Statements.Select(x => x.Column).FirstOrDefault(x => x is not null);

    public IEnumerable<ConstraintModel> Constraints() =>
        Statements.Select(x => x.Constraint).OfType<ConstraintModel>();

    /// <summary>The annotation of a statement <c>on (…)</c>, which belongs to the entity and not to the member.</summary>
    public string? OfTheEntity() =>
        Statements.FirstOrDefault(x => x.Constraint is { Targets.Count: > 0 })?.NewText;
}
