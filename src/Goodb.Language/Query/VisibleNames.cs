using System.Collections.Immutable;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The rows, <c>let</c> values, groups, and grouped-shape rows that an expression can name where it is written.
/// Each collection named by <c>let</c> keeps those of its declaration, so they are shared instead of copied.
/// </summary>
internal sealed record VisibleNames(
    ImmutableDictionary<string, RowSymbol> Rows,
    ImmutableDictionary<string, LetSymbol> Lets,
    ImmutableDictionary<string, GroupSymbol> Groups,
    ImmutableDictionary<string, GroupShapeRow> GroupShapes
)
{
    private static readonly ImmutableDictionary<string, RowSymbol> NoRows =
        ImmutableDictionary.Create<string, RowSymbol>(System.StringComparer.Ordinal);

    private static readonly ImmutableDictionary<string, LetSymbol> NoLets =
        ImmutableDictionary.Create<string, LetSymbol>(System.StringComparer.Ordinal);

    private static readonly ImmutableDictionary<string, GroupSymbol> NoGroups =
        ImmutableDictionary.Create<string, GroupSymbol>(System.StringComparer.Ordinal);

    private static readonly ImmutableDictionary<string, GroupShapeRow> NoGroupShapes =
        ImmutableDictionary.Create<string, GroupShapeRow>(System.StringComparer.Ordinal);

    /// <summary>
    /// The rows of the <c>from</c> below, which a <c>let</c> before it does not read (107); said where one is named.
    /// </summary>
    public ImmutableHashSet<string> RowsBelow { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>
    /// The parameters that the conditions around have shown to be there (#423). What a <c>let</c> named is read with those of its
    /// declaration, as it is with its names.
    /// </summary>
    public ImmutableHashSet<string> Shown { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>The row of a <c>join</c> that each reference of a row leads to, by the alias of its owner (120).</summary>
    public ImmutableDictionary<ReferenceOfRow, RowSymbol> Followed { get; init; } =
        ImmutableDictionary<ReferenceOfRow, RowSymbol>.Empty;

    public static VisibleNames Empty { get; } = new(NoRows, NoLets, NoGroups, NoGroupShapes);

    public static VisibleNames Of(RowSymbol root) =>
        new(NoRows.Add(root.Name, root), NoLets, NoGroups, NoGroupShapes);

    public LetSymbol? Let(string name) => Lets.TryGetValue(name, out var let) ? let : null;

    public GroupSymbol? Group(string name) =>
        Groups.TryGetValue(name, out var group) ? group : null;

    public GroupShapeRow? GroupShape(string name) =>
        GroupShapes.TryGetValue(name, out var row) ? row : null;

    public VisibleNames With(RowSymbol row) => this with { Rows = Rows.SetItem(row.Name, row) };

    public VisibleNames WithFollowed(ReferenceOfRow reference, RowSymbol row) =>
        Followed.ContainsKey(reference)
            ? this
            : this with
            {
                Followed = Followed.Add(reference, row),
            };

    public VisibleNames With(string name, LetSymbol let) =>
        this with
        {
            Lets = Lets.SetItem(name, let),
        };

    public VisibleNames With(GroupSymbol group) =>
        this with
        {
            Groups = Groups.SetItem(group.Name, group),
        };

    public VisibleNames With(GroupShapeRow row) =>
        this with
        {
            GroupShapes = GroupShapes.SetItem(row.Name, row),
        };
}

/// <summary>A reference of the row under an alias of the statement.</summary>
/// <param name="OwnerAlias">The alias of the row.</param>
/// <param name="Reference">The name of the reference.</param>
/// <param name="MayBeAbsent">Whether the path that follows it may lead to no row.</param>
internal readonly record struct ReferenceOfRow(
    string OwnerAlias,
    string Reference,
    bool MayBeAbsent
);
