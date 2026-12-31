namespace Goodb.SourceGeneration.Expressions;

/// <summary>Why an aggregate function, or a <c>when</c> inside one, is not written in a place, as the end of the message of <c>ORM612</c> says it.</summary>
internal static class AggregateRefusal
{
    public const string OutsideAQuery = "aggregates are only written in a 'query'";

    /// <summary>For a mutation, which takes two of them in one place (104).</summary>
    public const string InAMutation =
        "a mutation only takes 'any(from …)' and 'all(from …)', in the 'where' of an 'update' or of a 'delete'";

    /// <summary>For a <c>when</c> of a query inside the <c>where</c> of a write (104).</summary>
    public const string OfAFilterLeftOut =
        "a filter that is left out there would write more rows; give the parameter a value, or write another mutation";
}
