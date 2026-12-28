using System.Collections.Immutable;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The rows and the <c>let</c> values that an expression can name where it is written. Each collection named by
/// <c>let</c> keeps those of its declaration, so they are shared instead of copied.
/// </summary>
internal sealed record VisibleNames(
    ImmutableDictionary<string, RowSymbol> Rows,
    ImmutableDictionary<string, LetSymbol> Lets
)
{
    public static VisibleNames Empty { get; } =
        new(
            ImmutableDictionary.Create<string, RowSymbol>(System.StringComparer.Ordinal),
            ImmutableDictionary.Create<string, LetSymbol>(System.StringComparer.Ordinal)
        );

    public static VisibleNames Of(RowSymbol root) =>
        new(
            ImmutableDictionary
                .Create<string, RowSymbol>(System.StringComparer.Ordinal)
                .Add(root.Name, root),
            ImmutableDictionary.Create<string, LetSymbol>(System.StringComparer.Ordinal)
        );

    public LetSymbol? Let(string name) => Lets.TryGetValue(name, out var let) ? let : null;

    public VisibleNames With(RowSymbol row) => this with { Rows = Rows.SetItem(row.Name, row) };

    public VisibleNames With(string name, LetSymbol let) =>
        this with
        {
            Lets = Lets.SetItem(name, let),
        };
}
