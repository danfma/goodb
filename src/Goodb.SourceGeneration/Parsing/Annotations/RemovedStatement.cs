using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// A <c>constraint …;</c> or <c>annotation …;</c> of before annotations (028): read in full, so that it is one error
/// that shows its new text, and so that what it says is still checked.
/// </summary>
/// <param name="Name">The name of the constraint or annotation.</param>
/// <param name="Constraint">What a <c>constraint</c> declares, or <see langword="null"/>.</param>
/// <param name="Column">The column that <c>annotation column("…")</c> named.</param>
/// <param name="NewText">The annotation that says the same.</param>
/// <param name="Location">Where the name stands.</param>
internal sealed record RemovedStatement(
    string Name,
    ConstraintModel? Constraint,
    string? Column,
    string NewText,
    Diagnostics.LocationInfo Location
)
{
    /// <summary>Whether the next tokens are such a statement, and not a member called <c>constraint</c>.</summary>
    public static bool StartsAt(TokenStream tokens) =>
        (tokens.IsKeyword("constraint") || tokens.IsKeyword("annotation"))
        && tokens.Peek.Kind != TokenKind.Colon;

    public static RemovedStatement? Read(TokenStream tokens)
    {
        var isConstraint = tokens.Advance().Text == "constraint";

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected a name");
            tokens.SkipStatement();

            return null;
        }

        var name = tokens.Advance();

        var (arguments, expression, expressionText) = ReadParenthesized(
            tokens,
            isCheck: isConstraint && name.Text == "check"
        );

        var targets = ReadTargets(tokens);
        var sqlName = ReadSqlName(tokens);
        tokens.Expect(TokenKind.Semicolon, "';'");

        var location = tokens.LocationOf(name);

        return new RemovedStatement(
            name.Text,
            isConstraint && AnnotationCatalog.Find(name.Text)?.Constraint is { } kind
                ? new ConstraintModel(
                    kind,
                    new EquatableArray<ConstraintArg>([
                        .. arguments.Select(x => new ConstraintArg(
                            x.Value,
                            x.Kind == TokenKind.String
                        )),
                    ]),
                    new EquatableArray<string>([.. targets]),
                    new EquatableArray<CheckToken>([.. expression]),
                    sqlName,
                    location
                )
                : null,
            !isConstraint && name.Text == AnnotationCatalog.Column
                ? arguments.FirstOrDefault()?.Value
                : null,
            Written(name.Text, arguments, expressionText, targets, sqlName),
            location
        );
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
            : ValuesAsRead(name, arguments).ToList();

        if (sqlName is not null)
        {
            written.Add($"name: \"{sqlName}\"");
        }

        return written.Count == 0 ? $"@{name}" : $"@{name}({string.Join(", ", written)})";
    }

    // The values that generated what the old form did, as the converter writes them: a named argument was read by its
    // name, the others by their places, and a missing bound was 0.
    private static IEnumerable<string> ValuesAsRead(string name, List<AnnotationArgument> arguments)
    {
        string[] bounds = name switch
        {
            "min" or "min_exclusive" => ["min"],
            "max" or "max_exclusive" => ["max"],
            "max_length" or "min_length" or "length" => ["value"],
            "range" => ["min", "max"],
            _ => [],
        };

        if (bounds.Length == 0)
        {
            return name == "regex" && arguments.Count == 0 ? ["\"\""] : arguments.Select(Source);
        }

        var unnamed = arguments.Where(x => x.Name is null).ToList();

        return bounds.Select(
            (bound, place) =>
                (
                    arguments.FirstOrDefault(x => x.Name == bound)
                    ?? unnamed.ElementAtOrDefault(place)
                )
                    is { } argument
                    ? Source(argument)
                    : "0"
        );
    }

    private static string Source(AnnotationArgument argument) =>
        argument.Kind == TokenKind.String ? $"\"{argument.Value}\"" : argument.Value;

    // What stands between the parentheses: the expression of a check, or the arguments of anything else.
    private static (
        List<AnnotationArgument> Arguments,
        List<CheckToken> Expression,
        string ExpressionText
    ) ReadParenthesized(TokenStream tokens, bool isCheck)
    {
        var arguments = new List<AnnotationArgument>();

        if (!tokens.Accept(TokenKind.LeftParen))
        {
            return (arguments, [], string.Empty);
        }

        var first = tokens.Current;
        var expression = isCheck ? CheckExpressionReader.Read(tokens) : [];
        var expressionText = isCheck ? tokens.TextFrom(first) : string.Empty;

        if (!isCheck)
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
