namespace Goodb.Abstractions.Querying;

/// <summary>What a statement runs on a table with a policy (069).</summary>
/// <param name="Table">The table.</param>
/// <param name="Commands">The commands.</param>
public sealed record TableCommands(PolicedTable Table, PolicyCommands Commands);
