using System.Collections.Generic;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows and the <c>let</c> values that an expression can name where it is written.</summary>
internal sealed record VisibleNames(
    Dictionary<string, RowSymbol> Rows,
    Dictionary<string, LetSymbol> Lets
)
{
    public static VisibleNames Of(RowSymbol root) =>
        new(
            new(System.StringComparer.Ordinal) { [root.Name] = root },
            new(System.StringComparer.Ordinal)
        );

    public LetSymbol? Let(string name) => Lets.TryGetValue(name, out var let) ? let : null;

    /// <summary>The same names, to be added to without changing these.</summary>
    public VisibleNames Copy() =>
        new(new(Rows, System.StringComparer.Ordinal), new(Lets, System.StringComparer.Ordinal));
}
