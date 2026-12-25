using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>The options that each kind of collection takes, and what they say (034).</summary>
internal static class CollectionOptions
{
    public const string Order = "order";
    public const string Key = "key";

    private static readonly OptionDefinition[] All =
    [
        new(
            Order,
            [ReferenceKind.List],
            "a member, or a list of them in brackets, each optionally followed by 'desc'"
        ),
        new(Key, [ReferenceKind.Map], "one member of the element"),
    ];

    /// <summary>What the options of <paramref name="member"/> say, reporting those that say nothing there.</summary>
    public static DeclaredOptions Read(
        TokenStream tokens,
        IReadOnlyList<WrittenOption> options,
        ReferenceKind kind,
        string member
    )
    {
        var declared = new DeclaredOptions();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var option in options)
        {
            var definition = All.FirstOrDefault(x => x.Name == option.Name && x.IsOf(kind));
            var fault = Fault(definition, option, seen);

            if (fault is not null)
            {
                Report(tokens, option.Location, $"{fault}; a {kind} takes {TakenBy(kind)}");
                declared = declared with { IsRefused = true };

                continue;
            }

            declared =
                option.Name == Order
                    ? declared with
                    {
                        Order = OrderOf(option),
                    }
                    : declared with
                    {
                        Key = new CollectionKey(option.Values[0].Text, option.Location),
                    };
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

    /// <summary>Reports parentheses with nothing in them.</summary>
    public static void RefuseNone(TokenStream tokens, LocationInfo location, ReferenceKind kind) =>
        Report(
            tokens,
            location,
            $"there is no option between the parentheses; a {kind} takes {TakenBy(kind)}"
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
