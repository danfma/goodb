using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>The options that each kind of collection takes, and what they say (034).</summary>
internal static class CollectionOptions
{
    public const string Order = "order";
    public const string Key = "key";
    public const string Owner = "owner";

    private static readonly ReferenceKind[] Every =
    [
        ReferenceKind.Set,
        ReferenceKind.List,
        ReferenceKind.Bag,
        ReferenceKind.Map,
    ];

    private static readonly OptionDefinition[] All =
    [
        new(
            Order,
            [ReferenceKind.List],
            "a member, or a list of them in brackets, each optionally followed by 'desc'"
        ),
        new(Key, [ReferenceKind.Set, ReferenceKind.Map], "one member of the element"),
        new(Owner, Every, "one reference of the element"),
    ];

    /// <summary>
    /// What stands in parentheses at the current token, if anything does, and what the removed annotations in front of
    /// the member said, reporting what says nothing there.
    /// </summary>
    /// <param name="tokens">The tokens, after the type of the collection.</param>
    /// <param name="annotations">The <c>@order_by</c> and <c>@key</c> in front of the member.</param>
    /// <param name="kind">The kind of the collection.</param>
    /// <param name="declaration">The member and its type, as in <c>notes: Set&lt;Note&gt;</c>.</param>
    public static DeclaredOptions Read(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        ReferenceKind kind,
        string declaration
    )
    {
        var location = tokens.LocationOf(tokens.Current);
        var hasParentheses = tokens.Current.Kind == TokenKind.LeftParen;
        var written = hasParentheses ? CollectionOptionsReader.Read(tokens) : [];

        if (hasParentheses && written is { Count: 0 })
        {
            Report(
                tokens,
                location,
                $"there is no option between the parentheses; a {kind} takes {TakenBy(kind)}"
            );
        }

        var declared =
            written is null || (hasParentheses && written.Count == 0)
                ? new DeclaredOptions(IsRefused: true)
                : Declare(tokens, written, kind);

        return RemovedCollectionAnnotation.Declare(
            tokens,
            annotations,
            written ?? [],
            kind,
            declaration,
            declared
        );
    }

    /// <summary>Whether <paramref name="kind"/> takes the option <paramref name="name"/>.</summary>
    public static bool Takes(ReferenceKind kind, string name) =>
        All.Any(x => x.Name == name && x.IsOf(kind));

    /// <summary>What options that are written well say.</summary>
    public static DeclaredOptions With(DeclaredOptions declared, WrittenOption option) =>
        option.Name switch
        {
            Order => declared with { Order = OrderOf(option) },
            Key => declared with
            {
                Key = new CollectionKey(option.Values[0].Text, option.Location),
            },
            _ => declared with
            {
                Owner = new CollectionOwner(option.Values[0].Text, option.Location),
            },
        };

    private static DeclaredOptions Declare(
        TokenStream tokens,
        IReadOnlyList<WrittenOption> options,
        ReferenceKind kind
    )
    {
        var declared = new DeclaredOptions();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var option in options)
        {
            var definition = All.FirstOrDefault(x => x.Name == option.Name && x.IsOf(kind));

            if (Fault(definition, option, seen) is { } fault)
            {
                Report(tokens, option.Location, $"{fault}; a {kind} takes {TakenBy(kind)}");
                declared = declared with { IsRefused = true };
            }
            else
            {
                declared = With(declared, option);
            }
        }

        return declared;
    }

    /// <summary>Reports that <paramref name="member"/>, which is no collection, was given options.</summary>
    public static void Refuse(TokenStream tokens, LocationInfo location, string member) =>
        Report(
            tokens,
            location,
            $"'{member}' is no collection, so it takes no options; they are {string.Join(", ", All.Select(x => $"'{x.Name}' ({string.Join(", ", x.Kinds)})"))}"
        );

    private static string? Fault(
        OptionDefinition? definition,
        WrittenOption option,
        HashSet<string> seen
    )
    {
        if (definition is null)
        {
            return $"'{option.Name}' is not an option of it";
        }

        if (!seen.Add(option.Name))
        {
            return $"'{option.Name}' is written twice";
        }

        if (option.Values.Any(x => x.Kind == TokenKind.String))
        {
            return "a member is named without quotes";
        }

        return HasItsForm(option) ? null : $"'{option.Name}' takes {definition.Takes}";
    }

    private static bool HasItsForm(WrittenOption option) =>
        option.Values.All(x => x.IsName)
        && (
            option.Name == Order
                ? option.Values.Count > 0
                : !option.IsBracketed && !option.Values[0].IsDescending
        );

    private static CollectionOrder OrderOf(WrittenOption option) =>
        new(
            new EquatableArray<OrderMember>([
                .. option.Values.Select(x => new OrderMember(x.Text, x.IsDescending)),
            ]),
            option.Location
        );

    private static string TakenBy(ReferenceKind kind)
    {
        var names = All.Where(x => x.IsOf(kind)).Select(x => $"'{x.Name}'").ToList();

        return names.Count == 0 ? "no option" : string.Join(" and ", names);
    }

    private static void Report(TokenStream tokens, LocationInfo location, string problem) =>
        tokens.Report(DiagnosticDescriptors.InvalidCollectionOption, location, problem);

    private sealed record OptionDefinition(string Name, ReferenceKind[] Kinds, string Takes)
    {
        public bool IsOf(ReferenceKind kind) => Kinds.Contains(kind);
    }
}
