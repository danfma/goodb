namespace Goodb.SourceGeneration.Ir;

/// <summary>A table or a view that a view of the project reads and that something else makes (099).</summary>
/// <param name="Name">What the database calls it.</param>
/// <param name="Declaration">How the project declares it, as <c>external view ShopRevenue</c>.</param>
internal sealed record ExternalRead(TableRef Name, string Declaration);
