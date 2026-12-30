using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Key-part column naming on migrations/replay and bound-name extraction from computed assignment expressions
/// (040, 086).
/// </summary>
internal static class ReferredKey
{
    /// <summary>
    /// Whether each column that <paramref name="reference"/> has of its own is a part that is told by the member it
    /// refers to: it has several of them, or it holds a primary key of several columns. A kept column says so, and so
    /// does the one that a migration plans, or the two are not taken for one another (040, 086).
    /// </summary>
    /// <param name="reference">The reference.</param>
    /// <param name="target">The entity it refers to, or null while it is not there.</param>
    /// <param name="all">The columns of the reference, shared ones included.</param>
    public static bool IsNamedByParts(
        ReferenceModel reference,
        EntityModel? target,
        IReadOnlyList<ReferenceColumn> all
    ) =>
        all.Own().Count > 1
        || target is not null
            && EntityColumns.HasCompositeKey(target)
            && (
                !reference.HasExplicitKey
                || EntityColumns
                    .KeyMemberNames(target)
                    .All(x => reference.KeyParts.Any(part => PartName.MemberOf(part.Part) == x))
            );

    /// <summary>
    /// The names alone that may be the value of <paramref name="expression"/>: itself, or what '??' and '? :' choose.
    /// </summary>
    public static IEnumerable<NameExpression> NamesGiven(Expression? expression) =>
        expression?.Unwrapped switch
        {
            NameExpression { Segments.Count: 1 } name => [name],
            CoalesceExpression x => NamesGiven(x.Left).Concat(NamesGiven(x.Right)),
            ChoiceExpression x => NamesGiven(x.Then).Concat(NamesGiven(x.Otherwise)),
            _ => [],
        };
}
