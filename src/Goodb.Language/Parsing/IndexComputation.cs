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

    /// <summary>
    /// What the database computes of the member, where that is a column that the table keeps (116): the index is over the
    /// column, and has no expression.
    /// </summary>
    public IndexComputation? KeptAs { get; private init; }

    /// <summary>Whether the member is a column that the table keeps.</summary>
    public bool IsOfKeptMember => KeptAs is not null;

    /// <summary>
    /// The members, and the parts of references, that the expression reads, or that of the column: two rows that are alike
    /// in them are alike in the member too.
    /// </summary>
    public IEnumerable<string> NamesRead =>
        (KeptAs ?? this)
            .Expression?.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Select(x => x.Path)
        ?? [];

    /// <summary>The functions that the expression calls, of the database and of the language.</summary>
    public IEnumerable<FunctionExpression> Calls =>
        Expression?.DescendantsAndSelf().OfType<FunctionExpression>() ?? [];

    /// <param name="kept">What the database computes of the member.</param>
    public static IndexComputation OfKeptMember(IndexComputation kept) =>
        new(null, null) { KeptAs = kept };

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
