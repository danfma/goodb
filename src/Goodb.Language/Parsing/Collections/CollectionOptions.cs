using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>The options that each kind of collection takes, and what they say (034).</summary>
internal static class CollectionOptions
{
    public const string Order = "order";
    public const string Index = "index";
    public const string Start = "start";
    public const string Key = "key";
    public const string Owner = "owner";
    public const string From = "from";
    public const string Value = "value";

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
            "a member, or a list of them in brackets, each optionally followed by 'desc'",
            x => x.Values.Count > 0 && x.Values.All(v => v.IsName),
            (declared, x) => declared with { Order = OrderOf(x) }
        ),
        new(
            Index,
            [ReferenceKind.List],
            "one member of the element",
            IsOneMember,
            (declared, x) =>
                declared with
                {
                    Index = new CollectionIndex(x.Values[0].Text, x.Location),
                }
        ),
        new(
            Start,
            [ReferenceKind.List],
            "a whole constant",
            IsOneWholeNumber,
            (declared, x) =>
                declared with
                {
                    Start = new CollectionStart(x.Values[0].Text, x.Location),
                }
        )
        {
            NamesMembers = false,
        },
        new(
            Key,
            [ReferenceKind.Set, ReferenceKind.Map],
            "one member of the element",
            IsOneMember,
            (declared, x) => declared with { Key = new CollectionKey(x.Values[0].Text, x.Location) }
        ),
        new(
            Owner,
            Every,
            "one reference of the element",
            IsOneMember,
            (declared, x) =>
                declared with
                {
                    Owner = new CollectionOwner(x.Values[0].Text, x.Location),
                }
        ),
    ];

    /// <summary>
    /// What stands in parentheses at the current token, if anything does, reporting what says nothing there.
    /// </summary>
    /// <param name="tokens">The tokens, after the type of the collection.</param>
    /// <param name="kind">The kind of the collection.</param>
    /// <param name="element">The type of the elements, whose members the options name.</param>
    /// <returns>The options as written, and what they say.</returns>
    public static (IReadOnlyList<WrittenOption> Written, DeclaredOptions Declared) Read(
        TokenStream tokens,
        ReferenceKind kind,
        string element
    )
    {
        var location = tokens.LocationOf(tokens.Current);
        var hasParentheses = tokens.Current.Kind == TokenKind.LeftParen;
        var written = hasParentheses ? CollectionOptionsReader.Read(tokens, element, kind) : [];

        if (written is null)
        {
            return ([], new DeclaredOptions(IsRefused: true));
        }

        if (hasParentheses && written.Count == 0)
        {
            Report(
                tokens,
                location,
                $"there is no option between the parentheses; a {kind} takes {TakenBy(kind)}"
            );

            return (written, new DeclaredOptions(IsRefused: true));
        }

        return (written, Declare(tokens, written, kind));
    }

    /// <summary>
    /// Reads the options written after a collection of values, which takes none (037), reporting each.
    /// </summary>
    public static void RefuseForValues(TokenStream tokens, ReferenceKind kind, ReadValues? read)
    {
        if (tokens.Current.Kind != TokenKind.LeftParen)
        {
            return;
        }

        var location = tokens.LocationOf(tokens.Current);

        if (CollectionOptionsReader.Read(tokens, kind: kind, read: read) is not { } written)
        {
            return;
        }

        var takesNone = $"a {kind} of values takes no option";

        if (written.Count == 0)
        {
            Report(tokens, location, $"there is no option between the parentheses; {takesNone}");
        }

        foreach (var option in written)
        {
            if (option.Name is "table")
            {
                tokens.Report(
                    DiagnosticDescriptors.UnsupportedForm,
                    option.Location,
                    $"'{option.Name}' of a collection of values does not exist yet: the values are a column of their owner, or a member of an entity, as 'from:' says"
                );
            }
            else
            {
                Report(
                    tokens,
                    option.Location,
                    $"'{option.Name}' says nothing about values; {takesNone}"
                );
            }
        }
    }

    /// <summary>The options that <paramref name="kind"/> takes.</summary>
    public static IEnumerable<string> NamesOf(ReferenceKind kind) =>
        All.Where(x => x.IsOf(kind)).Select(x => x.Name);

    /// <summary>Whether a read of values from an entity (047) may say <paramref name="name"/> beside its own.</summary>
    public static bool TakesInRead(ReferenceKind kind, string name) =>
        // The values of a set tell themselves apart.
        name != Key
        || kind != ReferenceKind.Set;

    /// <summary>The options of a collection of values that is read from an entity (047).</summary>
    public static IEnumerable<string> NamesOfRead(ReferenceKind kind) =>
        new[] { From, Value }.Concat(NamesOf(kind).Where(x => TakesInRead(kind, x)));

    /// <summary>Whether <paramref name="kind"/> takes the option <paramref name="name"/>.</summary>
    public static bool Takes(ReferenceKind kind, string name) =>
        All.Any(x => x.Name == name && x.IsOf(kind));

    /// <summary>What options that are written well say.</summary>
    public static DeclaredOptions With(DeclaredOptions declared, WrittenOption option) =>
        All.First(x => x.Name == option.Name).Apply(declared, option);

    /// <summary>What the options say, reporting each that a collection of this kind does not take.</summary>
    public static DeclaredOptions Declare(
        TokenStream tokens,
        IReadOnlyList<WrittenOption> options,
        ReferenceKind kind
    )
    {
        var declared = new DeclaredOptions();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var option in options)
        {
            // What says that values are read from an entity, which a collection of entities is not.
            if (option.Name is From or Value)
            {
                tokens.Report(
                    DiagnosticDescriptors.InvalidReadOfValues,
                    option.Location,
                    $"'{option.Name}' is only of a collection of values; this one holds entities"
                );

                declared = declared with { IsRefused = true };

                continue;
            }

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
        Report(tokens, location, RefusalOf(member));

    /// <summary>What says that <paramref name="member"/>, which is no collection, takes no options.</summary>
    public static string RefusalOf(string member) =>
        $"'{member}' is no collection, so it takes no options; they are {string.Join(", ", All.Select(x => $"'{x.Name}' ({string.Join(", ", x.Kinds)})"))}";

    /// <summary>Whether some kind of collection takes an option of this name.</summary>
    public static bool IsOption(string name) => All.Any(x => x.Name == name);

    /// <summary>
    /// Skips the options written at the current token, if any, and reports that they go where <paramref name="alias"/> is
    /// used: the alias is still the collection that it names.
    /// </summary>
    public static void RefuseInAlias(TokenStream tokens, string alias)
    {
        if (tokens.Current.Kind != TokenKind.LeftParen)
        {
            return;
        }

        Report(
            tokens,
            tokens.LocationOf(tokens.Current),
            $"an alias takes no options; write them on the member, after '{alias}'"
        );

        CollectionOptionsReader.Read(tokens);
    }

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

        if (definition.NamesMembers && option.Values.Any(x => x.Kind == TokenKind.String))
        {
            return "a member is named without quotes";
        }

        return definition.HasItsForm(option) ? null : $"'{option.Name}' takes {definition.Takes}";
    }

    private static bool IsOneMember(WrittenOption option) =>
        !option.IsBracketed && option.Values[0] is { IsName: true, IsDescending: false };

    // Whether it fits the type of the member is for the rules of the schema, which know that type.
    private static bool IsOneWholeNumber(WrittenOption option) =>
        !option.IsBracketed
        && option.Values[0] is { Kind: TokenKind.Number, IsDescending: false } value
        && value.Text.TrimStart('-').All(x => x is >= '0' and <= '9');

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

    private sealed record OptionDefinition(
        string Name,
        ReferenceKind[] Kinds,
        string Takes,
        System.Func<WrittenOption, bool> HasItsForm,
        System.Func<DeclaredOptions, WrittenOption, DeclaredOptions> Apply
    )
    {
        /// <summary>Whether its values are members of the element, which stand without quotes.</summary>
        public bool NamesMembers { get; init; } = true;

        public bool IsOf(ReferenceKind kind) => Kinds.Contains(kind);
    }
}
