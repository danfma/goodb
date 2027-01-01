using System.Collections.Generic;
using System.Collections.Immutable;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;

namespace Goodb.SourceGeneration.Query;

/// <summary>One key declared by <c>by</c> in <c>group … by … into g</c> (087).</summary>
internal sealed record GroupKeySymbol(
    string Name,
    Operand Value,
    NameKind SymbolKind,
    LocationInfo Declaration
);

/// <summary>One member captured by <c>group { o.total; c.rate; net }</c> (087).</summary>
internal sealed record GroupFieldSymbol(
    string Name,
    Operand Value,
    NameKind SymbolKind,
    LocationInfo Declaration
);

/// <summary>What each group holds for <c>from x in g</c>: either a row of an entity or named members (087).</summary>
internal abstract record GroupRowPayload
{
    private GroupRowPayload() { }

    /// <summary>Grouped whole rows of an entity (<c>group o by …</c>).</summary>
    internal sealed record OfRow(RowSymbol Row) : GroupRowPayload;

    /// <summary>Grouped explicit shape members (<c>group { o.total; c.rate; net } by …</c>).</summary>
    internal sealed record OfFields(IReadOnlyDictionary<string, GroupFieldSymbol> Fields)
        : GroupRowPayload;
}

/// <summary>A group introduced by <c>group &lt;rows&gt; by &lt;key&gt;, … into g</c> (087).</summary>
internal sealed record GroupSymbol(
    string Name,
    LocationInfo Declaration,
    IReadOnlyDictionary<string, GroupKeySymbol> Keys,
    GroupRowPayload? Payload,
    ImmutableDictionary<string, RowSymbol> PreGroupRows,
    ImmutableHashSet<string> PreGroupLets,
    Stage Stage,
    QueryStages Stages,
    string RootAlias,
    int BlockDepth
)
{
    /// <summary>The grouped row, by the name that it had before <c>group</c>, or null where the group has a shape.</summary>
    public RowSymbol? GroupedRow => (Payload as GroupRowPayload.OfRow)?.Row;

    /// <summary>Whether <paramref name="name"/> was that of a row or of a <c>let</c> before the group.</summary>
    public bool HadBefore(string name) =>
        PreGroupRows.ContainsKey(name) || PreGroupLets.Contains(name);

    /// <summary>Whether <paramref name="member"/> names a member of the grouped rows rather than a group key.</summary>
    public bool HasRowMember(string member) =>
        Payload switch
        {
            GroupRowPayload.OfRow ofRow => ofRow.Row.Entity.HasMember(member),
            GroupRowPayload.OfFields ofFields => ofFields.Fields.ContainsKey(member),
            _ => false,
        };
}

/// <summary>A row alias inside <c>from x in g</c> when <c>g</c> was created from <c>group { … }</c> (087).</summary>
internal sealed record GroupShapeRow(
    string Name,
    LocationInfo Declaration,
    IReadOnlyDictionary<string, GroupFieldSymbol> Fields
);
