using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>One argument of an annotation, as written.</summary>
/// <param name="Name">The name before <c>:</c>, or <see langword="null"/> for a positional one.</param>
/// <param name="Value">The text of a string without its quotes, or the number or identifier.</param>
/// <param name="Kind">The kind of token the value is.</param>
internal sealed record AnnotationArgument(string? Name, string Value, TokenKind Kind)
{
    /// <summary>Whether <c>desc</c> follows it, which a member of an index and of the removed <c>@order_by</c> takes.</summary>
    public bool IsDescending { get; init; }

    /// <summary>Where the value stands.</summary>
    public LocationInfo? Location { get; init; }

    /// <summary>Where the part after <c>.</c> stands in <c>reference.part</c> (040), if there is one.</summary>
    public LocationInfo? PartLocation { get; init; }

    /// <summary>The texts of <c>("a", "b")</c>, which only the <c>to:</c> of a policy takes (065).</summary>
    public EquatableArray<AnnotationArgument>? Listed { get; init; }

    /// <summary>
    /// The call of a function of the database, which '@default' takes (066), and an index as a member (101).
    /// </summary>
    public FunctionExpression? Call { get; init; }

    /// <summary>The expression in parentheses that an index of a migration takes as a member (106).</summary>
    public Expression? Expression { get; init; }

    /// <summary>Whether a completion is asked for among the arguments of the call of an index.</summary>
    public bool IsOfCall { get; init; }

    /// <summary>The names in parentheses, of <c>include:</c> (063).</summary>
    public EquatableArray<AnnotationArgument> Items { get; init; } = new([]);

    /// <summary>
    /// Whether a cursor inside a parenthesized list stands after an item without a comma (where only <c>,</c> or
    /// <c>)</c> may follow, and no value completion applies).
    /// </summary>
    public bool ExpectsClosing { get; init; }
}

/// <summary><c>@name</c> or <c>@name(arguments)</c> as written, before anything says whether it may stand where it is.</summary>
/// <param name="Name">The name after <c>@</c>.</param>
/// <param name="Arguments">Positional and named arguments, in order.</param>
/// <param name="Check">The expression of <c>@check</c> and <c>@policy</c>, or that of <c>where:</c> (063).</param>
/// <param name="Text">The annotation as written.</param>
/// <param name="Location">Where its name stands.</param>
/// <param name="EndsInComma">Whether a <c>,</c> stands before the <c>)</c>.</param>
/// <param name="IsMalformed">Whether its parentheses could not be read, which is then already reported.</param>
internal sealed record Annotation(
    string Name,
    EquatableArray<AnnotationArgument> Arguments,
    Expression? Check,
    string Text,
    LocationInfo Location,
    bool EndsInComma,
    bool IsMalformed
)
{
    /// <summary>Whether a condition is written, in GoodbQL or in SQL.</summary>
    public bool IsConditional => Check is not null || Sql is not null || HasQuotedCondition;

    /// <summary>
    /// Whether a member of it is the call of a function (101) or an expression (106), as an index is taken to be.
    /// </summary>
    public bool HasExpression =>
        Arguments.Any(x => x.Name is null && (x.Call is not null || x.Expression is not null));

    /// <summary>Whether it says what two nulls are to each other, whichever it says (101).</summary>
    public bool SaysNulls => Arguments.Any(x => x.Name == AnnotationArguments.DistinctNulls);

    /// <summary>Whether it says that two nulls are one value, as only an index does (101).</summary>
    public bool AreNullsSame =>
        Arguments.Any(x => x is { Name: AnnotationArguments.DistinctNulls, Value: "false" });

    /// <summary>Whether it says that the last day of a period belongs to it (115).</summary>
    public bool IncludesEnd =>
        Arguments.Any(x => x is { Name: AnnotationArguments.IncludesEnd, Value: "true" });

    /// <summary>Whether it says that it is meant for the rows of every tenant (118).</summary>
    public bool IsAcrossTenants =>
        Arguments.Any(x =>
            x.Name == AnnotationArguments.AcrossTenants
            && x is { Kind: TokenKind.Identifier, Value: "true" }
        );

    /// <summary>Whether a condition is written in quotes, which is not read while the parentheses are being written.</summary>
    public bool HasQuotedCondition { get; init; }

    /// <summary>The database before <c>::</c>, of an annotation that takes one.</summary>
    public DatabaseName? Database { get; init; }

    /// <summary>The text of a <c>@check</c> with <c>language: "sql"</c> (061), with its escapes read.</summary>
    public string? Sql { get; init; }

    /// <summary>Whether <c>-> Target(…)</c> follows it, as in the removed <c>@foreign_key</c> of an entity (086).</summary>
    public bool HasRemovedTarget { get; init; }

    /// <summary>What of it a completion is asked for.</summary>
    public AnnotationCursor Cursor { get; init; }

    /// <summary>The word before the <c>::</c> of the one whose name is asked for.</summary>
    public string? DatabaseWritten { get; init; }

    /// <summary>Whether what is asked for is an argument, or a part of one.</summary>
    public bool AsksForAnArgument =>
        Cursor
            is AnnotationCursor.Argument
                or AnnotationCursor.AfterArgument
                or AnnotationCursor.SessionValue
                or AnnotationCursor.ModuleFunction;

    /// <summary>
    /// The members that the key and its <c>include:</c> have besides the one that is asked for, before and after it.
    /// Always empty during a build.
    /// </summary>
    public EquatableArray<string> OtherMembers { get; init; } = new([]);

    /// <summary>The module whose function or session value is asked for, as it is written.</summary>
    public string? ModuleWritten { get; init; }

    /// <summary>Whether this was read as an unprefixed rule inside a <c>rules</c> block or <c>alter entity</c> (085).</summary>
    public bool IsRule { get; init; }

    /// <summary>Whether it is read where only <c>rules</c> takes it, which only the place tells (085).</summary>
    public bool IsLeftOutsideRules { get; init; }

    /// <summary>Whether a message names this without <c>@</c>: a rule, or what has to be written as one.</summary>
    public bool IsNamedAsRule => IsRule || IsLeftOutsideRules;

    /// <summary>
    /// Expectations buffered while reading this annotation's parentheses, published only once its target is known.
    /// Always <see langword="null"/> during a build.
    /// </summary>
    public CapturedExpectations? Captured { get; init; }
}

/// <summary>Where in an annotation a completion is asked for.</summary>
internal enum AnnotationCursor
{
    None,
    Name,
    DatabaseName,
    Condition,
    Argument,

    /// <summary>Right after a completed argument with no comma, where only <c>,</c> or <c>)</c> may follow.</summary>
    AfterArgument,
    SessionValue,

    /// <summary>After <c>module.</c>, where the name of a function stands.</summary>
    ModuleFunction,
}
