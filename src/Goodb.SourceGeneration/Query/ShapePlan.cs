using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>What a shaped query selects, and the C# that turns each row into its nested records.</summary>
internal sealed record ShapePlan(
    IReadOnlyList<SqlSelectItem> Items,
    IReadOnlyList<SqlJoin> Joins,
    string Materializer,
    IReadOnlyList<string> Records,
    IReadOnlyList<string> CollectionDeclarations
);
