namespace Goodb.SourceGeneration.Expressions;

/// <summary>Why an aggregate function, or a <c>when</c> inside one, is not written in a place, as the end of the message of <c>ORM612</c> says it.</summary>
internal static class AggregateRefusal
{
    public const string OutsideAQuery = "aggregates are only written in a 'query'";

    /// <summary>For a mutation, which takes them over a query alone, in two places (104, 112).</summary>
    public const string InAMutation =
        "a mutation only takes 'any(from …)' and 'all(from …)' in the 'where' of an 'update' or of a 'delete', and an "
        + "aggregate over a query, as 'max(from …)', in the 'set' of an 'update'";

    /// <summary>For a <c>when</c> of a query inside the <c>where</c> of a write (104).</summary>
    public const string OfAFilterLeftOut =
        "a filter that is left out there would write more rows; give the parameter a value, or write another mutation";

    /// <summary>For a <c>when</c> of a query inside the <c>set</c> of an update (112).</summary>
    public const string OfAFilterLeftOutOfAValue =
        "a filter that is left out there would write another value; give the parameter a value, or write another mutation";
}
