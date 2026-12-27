using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>One argument of an annotation, as written.</summary>
/// <param name="Name">The name before <c>:</c>, or <see langword="null"/> for a positional one.</param>
/// <param name="Value">The text of a string without its quotes, or the number or identifier.</param>
/// <param name="Kind">The kind of token the value is.</param>
internal sealed record AnnotationArgument(string? Name, string Value, TokenKind Kind)
{
    /// <summary>Whether <c>desc</c> follows it, which only a member of the removed <c>@order_by</c> takes.</summary>
    public bool IsDescending { get; init; }

    /// <summary>Where the value stands.</summary>
    public LocationInfo? Location { get; init; }

    /// <summary>The texts of <c>("a", "b")</c>, which only the <c>to:</c> of a policy takes (065).</summary>
    public EquatableArray<AnnotationArgument>? Listed { get; init; }

    /// <summary>The call of a function of the database, which '@default' alone takes (066).</summary>
    public FunctionExpression? Call { get; init; }
}

/// <summary><c>@name</c> or <c>@name(arguments)</c> as written, before anything says whether it may stand where it is.</summary>
/// <param name="Name">The name after <c>@</c>.</param>
/// <param name="Arguments">Positional and named arguments, in order.</param>
/// <param name="Check">The expression of <c>@check</c>.</param>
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
    /// <summary>The database before <c>::</c>, of an annotation that takes one.</summary>
    public DatabaseName? Database { get; init; }

    /// <summary>The text of a <c>@check</c> with <c>language: "sql"</c> (061), with its escapes read.</summary>
    public string? Sql { get; init; }

    /// <summary>What of it a completion is asked for.</summary>
    public AnnotationCursor Cursor { get; init; }

    /// <summary>The word before the <c>::</c> of the one whose name is asked for.</summary>
    public string? DatabaseWritten { get; init; }
}

/// <summary>Where in an annotation a completion is asked for.</summary>
internal enum AnnotationCursor
{
    None,
    Name,
    DatabaseName,
    Condition,
    Argument,
}
