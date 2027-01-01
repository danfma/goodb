using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// A <c>constraint …;</c> or <c>annotation …;</c> of before annotations (028): read in full, so that it is one error
/// that shows its new text, and so that what it says is still checked.
/// </summary>
/// <param name="Name">The name of the constraint or annotation.</param>
/// <param name="Constraint">What a <c>constraint</c> declares, or <see langword="null"/>.</param>
/// <param name="Column">The column that <c>annotation column("…")</c> named.</param>
/// <param name="NewText">The annotation that says the same, or empty when there is nothing to write.</param>
/// <param name="Refusal">
/// Why the annotation of the name is not written, since the compiler would refuse it, or <see langword="null"/>.
/// </param>
/// <param name="Location">Where the name stands.</param>
internal sealed record RemovedStatement(
    string Name,
    ConstraintModel? Constraint,
    string? Column,
    string NewText,
    Diagnostics.LocationInfo Location,
    string? Refusal = null
)
{
    /// <summary>The text of the whole statement, or of the modifier.</summary>
    public Diagnostics.TextSpan Span { get; init; } = Location.TextSpan;

    /// <summary>Whether no annotation has the name, so that none says what this said.</summary>
    public bool HasNoAnnotation => AnnotationCatalog.Find(Name) is null;

    /// <summary>Whether it declares what is judged by the members of the entity: a check, or a key that names them.</summary>
    public bool IsAboutTheEntity =>
        Constraint
            is { Kind: ConstraintKind.Check }
                or { Kind: ConstraintKind.Primary or ConstraintKind.Unique, Targets.Count: > 0 };

    /// <summary>What the annotation declares: a key is written without the values that the old form had.</summary>
    public ConstraintModel? AsAnnotation =>
        Constraint is { Kind: ConstraintKind.Primary or ConstraintKind.Unique }
            ? Constraint with
            {
                Args = new EquatableArray<ConstraintArg>([]),
            }
            : Constraint;

    /// <summary>The statement with no annotation written for it.</summary>
    public RemovedStatement Refused(string reason) =>
        this with
        {
            NewText = string.Empty,
            Refusal = reason,
        };

    /// <summary>
    /// The statement as it is, or refused when it is about the entity and <paramref name="takes"/> does not take it.
    /// </summary>
    public RemovedStatement HeldTo(System.Func<ConstraintModel, bool> takes) =>
        Refusal is null && IsAboutTheEntity && !takes(AsAnnotation!)
            ? Refused($"as '@{Name}' does not take what was said here")
            : this;

    /// <summary>Whether the next tokens are such a statement, and not a member called <c>constraint</c>.</summary>
    public static bool StartsAt(TokenStream tokens) =>
        (tokens.IsKeyword("constraint") || tokens.IsKeyword("annotation"))
        && tokens.Peek.Kind != TokenKind.Colon;

    public static RemovedStatement? Read(TokenStream tokens)
    {
        var keyword = tokens.Advance();
        var isConstraint = keyword.Text == "constraint";

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected a name");
            tokens.SkipStatement();

            return null;
        }

        var name = tokens.Advance();

        if (
            ReadParenthesized(tokens, isCheck: isConstraint && name.Text == "check")
            is not var (arguments, expression, expressionText)
        )
        {
            return null;
        }

        var targets = ReadTargets(tokens);
        var sqlName = ReadSqlName(tokens);

        tokens.EndsItem(
            inBlock: true,
            startsNext: () =>
                tokens.Current.Kind == TokenKind.Identifier
                || AnnotationReader.StartsAnnotation(tokens.Current)
        );

        var span = tokens.SpanFrom(keyword.Start);

        var location = tokens.LocationOf(name);

        // An empty column name has always meant no name of its own, so no annotation says the same.
        var column =
            !isConstraint && name.Text == AnnotationCatalog.Column
                ? arguments.FirstOrDefault()?.Value
                : null;

        var constraint =
            isConstraint && AnnotationCatalog.Find(name.Text)?.Constraint is { } kind
                ? new ConstraintModel(
                    kind,
                    new EquatableArray<ConstraintArg>([
                        .. InBoundOrder(name.Text, arguments)
                            .Select(x => new ConstraintArg(
                                TextLiteral.DecodeSchema(x.Value),
                                x.Kind == TokenKind.String
                            )),
                    ]),
                    new EquatableArray<string>([.. targets]),
                    expression,
                    sqlName,
                    location
                )
                : null;

        var isSaid = column?.Length != 0 && AnnotationCatalog.Find(name.Text) is not null;

        var refusal = isSaid
            ? RefusalOf(isConstraint, name.Text, constraint, arguments, sqlName)
            : null;

        return new RemovedStatement(
            name.Text,
            constraint,
            column,
            isSaid && refusal is null
                ? Written(name.Text, arguments, expressionText, targets, sqlName)
                : string.Empty,
            location,
            refusal
        )
        {
            Span = span,
        };
    }

    // Why the compiler would refuse the annotation that says the same, or null when it takes it.
    private static string? RefusalOf(
        bool isConstraint,
        string name,
        ConstraintModel? constraint,
        List<AnnotationArgument> arguments,
        string? sqlName
    )
    {
        if (sqlName?.Length == 0)
        {
            return "as a name after 'as' cannot be empty";
        }

        var isTaken = constraint is null
            ? name == AnnotationCatalog.Column
                && arguments is [{ Kind: TokenKind.String, Name: null }]
            // A key is written with its targets alone.
            : constraint.Kind is ConstraintKind.Primary or ConstraintKind.Unique
                || ConstraintShape.Expected(constraint) is null;

        if (isTaken)
        {
            return null;
        }

        var keyword = isConstraint ? "constraint" : "annotation";

        return constraint is null && name != AnnotationCatalog.Column
            ? $"as '{keyword} {name}' never said what '@{name}' says"
            : $"as '@{name}' does not take what was said here";
    }

    private static string Written(
        string name,
        List<AnnotationArgument> arguments,
        string expression,
        List<string> targets,
        string? sqlName
    )
    {
        var written =
            name == "check" ? [expression]
            : name is "primary" or "unique" ? [.. targets]
            : ValuesAsWritten(name, arguments).ToList();

        if (sqlName is not null)
        {
            written.Add($"name: \"{sqlName}\"");
        }

        return written.Count == 0 ? $"@{name}" : $"@{name}({string.Join(", ", written)})";
    }

    // The values as written, those of a range in the order of its bounds.
    private static IEnumerable<string> ValuesAsWritten(
        string name,
        List<AnnotationArgument> arguments
    ) => InBoundOrder(name, arguments).Select(Source);

    private static IEnumerable<AnnotationArgument> InBoundOrder(
        string name,
        List<AnnotationArgument> arguments
    ) => name == "range" ? arguments.OrderBy(x => x.Name == "max" ? 1 : 0) : arguments;

    private static string Source(AnnotationArgument argument) =>
        argument.Kind == TokenKind.String ? $"\"{argument.Value}\"" : argument.Value;

    // What stands between the parentheses: the expression of a check, or the arguments of anything else. Null when the
    // expression cannot be read, which is then reported and the statement skipped.
    private static (
        List<AnnotationArgument> Arguments,
        Expression? Expression,
        string ExpressionText
    )? ReadParenthesized(TokenStream tokens, bool isCheck)
    {
        var arguments = new List<AnnotationArgument>();
        Expression? expression = null;
        var expressionText = string.Empty;

        if (!tokens.Accept(TokenKind.LeftParen))
        {
            return (arguments, expression, expressionText);
        }

        if (isCheck)
        {
            var first = tokens.Current;
            var opened = tokens.Position;
            expression = tokens.ReadCheck("'check'", takesFunctions: true);
            expressionText = tokens.TextFrom(first);

            if (expression is null)
            {
                tokens.SkipPastClosingParenthesis(opened);
                tokens.SkipStatement();

                return null;
            }
        }
        else
        {
            ReadArguments(tokens, arguments);
        }

        tokens.Expect(TokenKind.RightParen, "')'");

        return (arguments, expression, expressionText);
    }

    private static void ReadArguments(TokenStream tokens, List<AnnotationArgument> arguments)
    {
        while (tokens.Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            var argumentName =
                tokens.Current.Kind == TokenKind.Identifier && tokens.Peek.Kind == TokenKind.Equals
                    ? tokens.Advance().Text
                    : null;

            if (argumentName is not null)
            {
                tokens.Advance();
            }

            if (AnnotationReader.ReadValue(tokens, argumentName) is not { } argument)
            {
                return;
            }

            arguments.Add(argument);

            if (!tokens.Accept(TokenKind.Comma))
            {
                return;
            }
        }
    }

    private static List<string> ReadTargets(TokenStream tokens)
    {
        var targets = new List<string>();

        if (!tokens.IsKeyword("on"))
        {
            return targets;
        }

        tokens.Advance();
        tokens.Expect(TokenKind.LeftParen, "'(' after 'on'");

        while (tokens.Current.Kind == TokenKind.Identifier)
        {
            targets.Add(tokens.Advance().Text);
            tokens.Accept(TokenKind.Comma);
        }

        tokens.Expect(TokenKind.RightParen, "')' to close 'on (…)'");

        return targets;
    }

    private static string? ReadSqlName(TokenStream tokens)
    {
        if (!tokens.IsKeyword("as"))
        {
            return null;
        }

        tokens.Advance();

        if (tokens.Current.Kind is TokenKind.Identifier or TokenKind.String)
        {
            return tokens.Advance().Text;
        }

        tokens.Error("expected a constraint name after 'as'");

        return null;
    }
}
