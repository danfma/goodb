using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Whether a <c>check</c> has an instant before the <c>+</c> or the <c>-</c> that the cursor follows, where a duration
/// stands and nothing else (126). A unit asks its scope, which a check has none of.
/// </summary>
internal static class MovedInstant
{
    /// <param name="addedTo">What is before the sign, or null where the cursor follows none.</param>
    /// <param name="entity">The entity whose members the check reads.</param>
    /// <param name="scalarType">The type of <c>value</c> in the check of a scalar, or null.</param>
    /// <param name="subject">What the completion is about.</param>
    public static bool Is(
        Expression? addedTo,
        string? entity,
        string? scalarType,
        CompletionSubject subject
    ) =>
        addedTo is not null
        && TypeOf(addedTo, entity, scalarType, subject) is "DateTime" or "LocalDateTime";

    // A sum and a '??' are of the type of their left side.
    private static string? TypeOf(
        Expression expression,
        string? entity,
        string? scalarType,
        CompletionSubject subject
    ) =>
        expression switch
        {
            ArithmeticExpression sum => TypeOf(sum.Left, entity, scalarType, subject),
            CoalesceExpression choice => TypeOf(choice.Left, entity, scalarType, subject),
            GroupedExpression grouped => TypeOf(grouped.Inner, entity, scalarType, subject),
            NameExpression { Segments.Count: 1 } name => scalarType
                ?? MemberType(name.Path, entity, subject),
            _ => null,
        };

    private static string? MemberType(string member, string? entity, CompletionSubject subject) =>
        entity is null
            ? null
            : subject
                .Entities.Referred(subject.Module, entity)
                ?.SeenFrom(string.Empty)
                .Model.Properties.FirstOrDefault(x => x.Name == member)
                ?.DslType;
}
