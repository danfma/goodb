using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.SemanticTokens;

/// <summary>The type and the modifiers of a token, as the legend of the server numbers them.</summary>
internal readonly record struct TokenClass(int Type, int Modifiers);

/// <summary>
/// The types and modifiers that tokens are told by, and which of them each kind of name has. The colors of Zed for them
/// are those of the tree-sitter queries, in <c>semantic_token_rules.json</c>.
/// </summary>
internal static class TokenLegend
{
    public static readonly string[] Types =
    [
        "namespace",
        "type",
        "parameter",
        "variable",
        "property",
        "function",
        "method",
        "decorator",
        "keyword",
    ];

    public static readonly string[] Modifiers = ["defaultLibrary", "readonly"];

    private const int DefaultLibrary = 1;
    private const int ReadOnly = 2;

    /// <returns>The class of the token, or <see langword="null"/> for a name that keeps the color it has.</returns>
    public static TokenClass? ClassOf(Name name) =>
        name.Kind switch
        {
            // The queries color the module of a call as a member, and its declaration as a variable.
            NameKind.Module when name.Location != name.Declaration => null,
            NameKind.Module => Of("namespace"),
            NameKind.Entity
            or NameKind.Trait
            or NameKind.Scalar
            or NameKind.Record
            or NameKind.Alias
            or NameKind.RecordType => Of("type"),
            NameKind.ValueType => Of("type", DefaultLibrary),
            NameKind.Parameter => Of("parameter"),
            NameKind.Let or NameKind.Binding => Of("variable", ReadOnly),
            NameKind.SessionValue when name.Location == name.Declaration => Of("variable"),
            NameKind.SessionValue => Of("variable", ReadOnly),
            NameKind.RowAlias or NameKind.GroupAlias => Of("variable"),
            NameKind.Member
            or NameKind.BuiltinMember
            or NameKind.ComputedMember
            or NameKind.ResultMember
            or NameKind.GroupKey
            or NameKind.Group
            or NameKind.ArgumentName
            or NameKind.CollectionOption => Of("property"),
            NameKind.Query
            or NameKind.Mutation
            or NameKind.DatabaseFunction
            or NameKind.WrittenFunction => Of("function"),
            NameKind.Function or NameKind.AggregateFunction => Of("function", DefaultLibrary),
            NameKind.Method => Of("method"),
            NameKind.Annotation => Of("decorator"),
            NameKind.AtomicBlock
            or NameKind.Rules
            or NameKind.Rule
            or NameKind.JsonCast
            or NameKind.InZone
            or NameKind.ValueCast => Of("keyword"),
            // The words 'Set', 'List', 'Bag' and 'Map' have no style of their own in the queries, and a database has two:
            // one before an annotation, and one before the name of a function.
            NameKind.CollectionType or NameKind.Database or NameKind.Extension => null,
            _ => throw new NotSupportedException($"Unknown kind of name: {name.Kind}"),
        };

    private static TokenClass Of(string type, int modifiers = 0) =>
        new(Array.IndexOf(Types, type), modifiers);
}
