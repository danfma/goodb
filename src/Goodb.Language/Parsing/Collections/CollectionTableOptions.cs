using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>The options of a collection with a table of its own, each a name in the database, in quotes (048).</summary>
internal static class CollectionTableOptions
{
    public const string Table = "table";
    private const string Schema = "schema";
    private const string Owner = "owner";
    private const string Key = "key";
    private const string Index = "index";
    private const string Value = "value";

    /// <summary>
    /// Reads the parentheses at the current token and gives the names they say, or null after reporting what is wrong
    /// with them.
    /// </summary>
    public static CollectionTableNames? Read(TokenStream tokens, ReferenceKind kind)
    {
        if (CollectionOptionsReader.Read(tokens, kind: kind) is not { } written)
        {
            return null;
        }

        var names = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var isRefused = false;
        var table = written.First(x => x.Name == Table);

        foreach (var option in written)
        {
            if (Fault(option, kind, names) is { } fault)
            {
                tokens.Report(
                    DiagnosticDescriptors.InvalidCollectionTableOption,
                    option.Location,
                    fault
                );

                isRefused = true;
            }
            else
            {
                names.Add(option.Name, option.Values[0].Text);
            }
        }

        if (isRefused)
        {
            return null;
        }

        return new CollectionTableNames(
            names[Table],
            Optional(names, Schema),
            Optional(names, Owner),
            Optional(names, Key),
            Optional(names, Index),
            Optional(names, Value),
            table.Location
        );
    }

    private static string? Fault(
        WrittenOption option,
        ReferenceKind kind,
        Dictionary<string, string> names
    )
    {
        if (!Takes(kind, option.Name))
        {
            return $"'{option.Name}' is no option of a {kind} with a table; it takes {TakenBy(kind)}";
        }

        if (names.ContainsKey(option.Name))
        {
            return $"'{option.Name}' is written twice";
        }

        if (option.IsBracketed || option.Values[0].Kind != TokenKind.String)
        {
            return $"'{option.Name}' of a collection with a table is a name in the database, written in quotes";
        }

        if (option.Values[0].Text.Length == 0)
        {
            return $"'{option.Name}' is an empty name";
        }

        return null;
    }

    private static bool Takes(ReferenceKind kind, string name) => NamesOf(kind).Contains(name);

    public static string[] NamesOf(ReferenceKind kind) =>
        kind switch
        {
            ReferenceKind.Map => [Table, Schema, Owner, Key, Value],
            ReferenceKind.List => [Table, Schema, Owner, Index, Value],
            _ => [Table, Schema, Owner, Value],
        };

    private static string TakenBy(ReferenceKind kind) =>
        string.Join(", ", NamesOf(kind).Select(x => $"'{x}'"));

    private static string? Optional(Dictionary<string, string> names, string option) =>
        names.TryGetValue(option, out var name) ? name : null;
}
