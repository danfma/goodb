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

    /// <summary>One whose member is a column that the table keeps (116), which the index is over.</summary>
    public static IndexComputation OfKeptMember { get; } =
        new(null, null) { IsOfKeptMember = true };

    /// <summary>Whether the member is a column that the table keeps.</summary>
    public bool IsOfKeptMember { get; private init; }

    /// <summary>The members, and the parts of references, that the expression reads.</summary>
    public IEnumerable<string> NamesRead =>
        Expression?.DescendantsAndSelf().OfType<NameExpression>().Select(x => x.Path) ?? [];

    /// <summary>The functions that the expression calls, of the database and of the language.</summary>
    public IEnumerable<FunctionExpression> Calls =>
        Expression?.DescendantsAndSelf().OfType<FunctionExpression>() ?? [];

    /// <param name="expression">It, whose own parentheses say nothing of the index.</param>
    public static IndexComputation Of(Expression expression) =>
        new(ExpressionGroups.Canonical(expression), null);

    /// <summary>The same with <paramref name="change"/> made to its expression, where it has one.</summary>
    public IndexComputation With(System.Func<Expression, Expression> change) =>
        Expression is null ? this : Of(change(Expression));

    /// <summary>The same with <paramref name="change"/> made to each call.</summary>
    public IndexComputation WithCalls(System.Func<FunctionExpression, FunctionExpression> change)
    {
        return With(Changed);

        Expression Changed(Expression part)
        {
            var whole = part.WithChildren(Changed);

            return whole is FunctionExpression called ? change(called) : whole;
        }
    }

    public static IndexComputation Refused(string problem) => new(null, problem);
}
