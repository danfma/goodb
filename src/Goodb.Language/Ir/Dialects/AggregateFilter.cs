namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>The <c>FILTER</c> of an aggregate as it is written; empty where the aggregate reads every row (087).</summary>
/// <param name="Clause">That of the aggregate.</param>
/// <param name="OfNulls">
/// That of the rows among them without a value, for a count of distinct values that counts a missing one; empty for any
/// other aggregate.
/// </param>
internal readonly record struct AggregateFilter(string Clause, string OfNulls);
