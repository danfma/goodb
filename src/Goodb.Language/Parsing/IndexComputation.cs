using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What an index is over where it is over a member that an extension computes (106).</summary>
/// <param name="Expression">
/// The expression over the members of the entity: that of the body, with all that it calls and reads written in its place.
/// It is what a migration holds. Null until the extensions of the project are known, and where the body gives none.
/// </param>
/// <param name="Problem">Why an index is not over it, or null.</param>
internal sealed record IndexComputation(Expression? Expression, string? Problem)
{
    /// <summary>One of which nothing is known, or whose body is refused where it is written.</summary>
    public static IndexComputation Untold { get; } = new(null, null);

    /// <summary>One that no extension gives the entity.</summary>
    public static IndexComputation OfNoMember { get; } = new(null, null) { IsOfNoMember = true };

    /// <summary>Whether the entity has no computed member of the name, and another one has.</summary>
    public bool IsOfNoMember { get; private init; }

    /// <summary>The members, and the parts of references, that the expression reads.</summary>
    public IEnumerable<string> NamesRead =>
        Expression?.DescendantsAndSelf().OfType<NameExpression>().Select(x => x.Path) ?? [];

    /// <param name="expression">It, whose own parentheses say nothing of the index.</param>
    public static IndexComputation Of(Expression expression) =>
        new(ExpressionGroups.Canonical(expression), null);

    public static IndexComputation Refused(string problem) => new(null, problem);
}
