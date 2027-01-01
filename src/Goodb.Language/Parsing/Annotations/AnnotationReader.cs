using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Reads the annotations of a declaration.</summary>
internal static class AnnotationReader
{
    public static List<Annotation> Read(TokenStream tokens)
    {
        var annotations = new List<Annotation>();

        while (StartsAnnotation(tokens.Current))
        {
            ReadNext(tokens, annotations);
        }

        return annotations;
    }

    /// <summary>
    /// Reads annotations in front of a declaration or, with <paramref name="isInChange"/>, after <c>add</c> or
    /// <c>remove</c>, so that a rule of an entity among them is named as it has to be written.
    /// </summary>
    public static List<Annotation> ReadInFront(TokenStream tokens, bool isInChange = false) =>
        ReadAt(tokens, OldRuleLookAhead.SiteOfAnnotations(tokens, isInChange));

    /// <summary>
    /// Reads the annotations after the type of a member: continues across lines (Rule 5), stopping before a top-level
    /// declaration preceded by annotations when the enclosing <c>}</c> is missing (090).
    /// </summary>
    public static List<Annotation> ReadForMember(TokenStream tokens)
    {
        var annotations = new List<Annotation>();

        while (StartsAnnotation(tokens.Current))
        {
            if (tokens.StartsNewLine && tokens.StartsStatement())
            {
                break;
            }

            ReadNext(tokens, annotations);
        }

        return annotations;
    }

    /// <summary>
    /// Reads annotations starting on the same line where the previous token ended (Rule 7): arguments inside
    /// parentheses may wrap across lines, and another annotation on the closing parenthesis's line still belongs to the
    /// declaration.
    /// </summary>
    public static List<Annotation> ReadOnSameLine(TokenStream tokens)
    {
        var annotations = new List<Annotation>();

        while (StartsAnnotation(tokens.Current) && !tokens.StartsNewLine)
        {
            ReadNext(tokens, annotations);
        }

        return annotations;
    }

    private static void ReadNext(TokenStream tokens, List<Annotation> annotations)
    {
        var at = tokens.Advance();

        if (at.Kind == TokenKind.Cursor)
        {
            annotations.Add(ReadAsked(tokens, at, AnnotationCursor.Name));

            return;
        }

        // '@name' is one token; '@' alone has no name, whatever comes after it.
        if (at.Kind == TokenKind.Parameter)
        {
            Add(annotations, ReadNamed(tokens, at, NameOf(at)));

            return;
        }

        tokens.Report(
            DiagnosticDescriptors.SyntaxError,
            tokens.LocationOf(at),
            "expected the name of an annotation right after '@'"
        );

        // Read all the same when it is surely one, so that the space is the only thing reported.
        if (NamesAnnotation(tokens))
        {
            Add(annotations, ReadNamed(tokens, at, tokens.Advance()));
        }
    }

    /// <summary>
    /// Reads one unprefixed rule declaration: <c>name(…)</c> or <c>database::name(…)</c>, as inside a <c>rules</c>
    /// block or after <c>add</c>/<c>remove</c>/<c>adopt</c> in <c>alter entity</c> (085).
    /// </summary>
    public static Annotation? ReadRule(TokenStream tokens)
    {
        if (tokens.IsAtCursor)
        {
            return ReadAsked(tokens, tokens.Advance(), AnnotationCursor.Name, isRule: true);
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            return null;
        }

        var first = tokens.Advance();

        return ReadNamed(tokens, first, first, isRule: true);
    }

    /// <summary>
    /// Reads those after the name of an entity or a trait, where neither <c>@table</c> nor entity rules belong (038, 085):
    /// each is refused, and returned to be applied all the same.
    /// </summary>
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="declaration">What they stand on, such as <c>entity User</c>.</param>
    /// <param name="site">
    /// <see cref="OldRuleSite.Change"/> after <c>alter entity</c>, which has no <c>rules</c> block, and
    /// <see cref="OldRuleSite.None"/> for a record, which takes no rule.
    /// </param>
    public static List<Annotation> ReadAfterName(
        TokenStream tokens,
        string declaration,
        OldRuleSite site
    )
    {
        var annotations = ReadAt(tokens, site);

        foreach (var annotation in annotations)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                MisplacedAfterName(annotation, declaration, site)
            );
        }

        return annotations;
    }

    private static string MisplacedAfterName(
        Annotation annotation,
        string declaration,
        OldRuleSite site
    )
    {
        if (annotation.Name == AnnotationCatalog.Table)
        {
            return $"'@{annotation.Name}' goes before '{declaration}', not after its name";
        }

        var named = RuleNaming.Quoted(annotation.IsNamedAsRule, annotation.Name);
        var isEntityRule = RuleNaming.IsEntityRule(annotation.Name);

        if (isEntityRule && site == OldRuleSite.Change)
        {
            return $"{named} does not go after the name of 'alter {declaration}': a rule is changed by 'add' and 'remove'";
        }

        if (isEntityRule && site == OldRuleSite.Declaration)
        {
            return $"{named} goes in the 'rules' block of '{declaration}', not after its name";
        }

        return !isEntityRule && AnnotationCatalog.IsOfAMember(annotation.Name)
            ? $"{named} goes after the type of a member, not after the name of '{declaration}'"
            : $"{named} does not go after the name of '{declaration}'";
    }

    private static void Add(List<Annotation> annotations, Annotation? annotation)
    {
        if (annotation is not null)
        {
            annotations.Add(annotation);
        }
    }

    // '@name' or '@database::name' (or unprefixed 'name' / 'database::name' when isRule). Null once what names none is reported.
    private static Annotation? ReadNamed(
        TokenStream tokens,
        Token at,
        Token first,
        bool isRule = false
    )
    {
        if (!tokens.Accept(TokenKind.DoubleColon))
        {
            return ReadOne(tokens, at, first, isRule);
        }

        if (tokens.IsAtCursor)
        {
            var asked = ReadAsked(tokens, tokens.Advance(), AnnotationCursor.DatabaseName, isRule);

            return asked with
            {
                DatabaseWritten = first.Text,
            };
        }

        // What stands on the next line is another declaration: the name is still being written.
        if (tokens.Current.Kind != TokenKind.Identifier || tokens.StartsNewLine)
        {
            tokens.Report(
                DiagnosticDescriptors.SyntaxError,
                tokens.LocationOf(tokens.Previous),
                isRule
                    ? "expected the name of a rule after '::'"
                    : "expected the name of an annotation after '::'"
            );

            return null;
        }

        var name = tokens.Advance();

        return OfDatabase(tokens, ReadOne(tokens, at, name, isRule), first, name, isRule);
    }

    // What is wrong with the prefix is reported, and nothing else follows: an annotation of the model is read without it,
    // and one that takes a database is dropped.
    private static Annotation? OfDatabase(
        TokenStream tokens,
        Annotation annotation,
        Token database,
        Token name,
        bool isRule = false
    )
    {
        var definition = AnnotationCatalog.Find(annotation.Name);
        var named = DatabaseName.Named(database.Text);

        if (named is null)
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownDatabase,
                tokens.LocationOf(database),
                database.Text,
                DatabaseName.Listed()
            );
        }
        else
        {
            tokens.Said?.Word(database, NameKind.Database);
        }

        if (definition is null)
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownDatabaseAnnotation,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, $"{database.Text}::{annotation.Name}"),
                AnnotationCatalog.Listed(annotation.IsNamedAsRule)
            );

            return null;
        }

        var unprefixed = annotation with
        {
            Text = (isRule ? string.Empty : "@") + tokens.TextFrom(name),
        };

        if (definition.Databases.Count == 0)
        {
            if (named is not null)
            {
                tokens.Report(
                    DiagnosticDescriptors.AnnotationTakesNoDatabase,
                    annotation.Location,
                    RuleNaming.Quoted(annotation.IsNamedAsRule, annotation.Name)
                );
            }

            return unprefixed with
            {
                Cursor = AnnotationCursor.None,
            };
        }

        if (named is { } taken && definition.Databases.Contains(taken))
        {
            return annotation with { Database = named };
        }

        if (named is not null && definition.Refusal is { } refusal)
        {
            tokens.Report(
                refusal.Descriptor,
                annotation.Location,
                refusal.ArgumentsFor(annotation.IsNamedAsRule)
            );
        }

        // Dropped, so that nothing else is said of it: without its prefix it would be another annotation.
        return null;
    }

    /// <summary>A string, a number or an identifier; <see langword="null"/> and an error for anything else.</summary>
    public static AnnotationArgument? ReadValue(TokenStream tokens, string? name)
    {
        if (tokens.Current.Kind == TokenKind.Minus && tokens.Peek.IsNumber)
        {
            tokens.Advance();

            return new AnnotationArgument(name, "-" + tokens.Advance().Text, TokenKind.Number);
        }

        if (
            !tokens.Current.IsNumber
            && tokens.Current.Kind is not (TokenKind.String or TokenKind.Identifier)
        )
        {
            tokens.Error("expected an argument value");

            return null;
        }

        var value = tokens.Advance();
        var kind = value.IsNumber ? TokenKind.Number : value.Kind;

        return new AnnotationArgument(name, value.Text, kind);
    }

    private static bool StartsExpression(TokenStream tokens) =>
        tokens.TakesIndexExpressions && tokens.Current.Kind == TokenKind.LeftParen;

    private static AnnotationArgument? ReadExpression(TokenStream tokens) =>
        tokens.ReadExpressionOfIndex() is { } expression ? Written(expression) : null;

    private static AnnotationArgument Written(Expression expression) =>
        new(null, ExpressionText.Of(expression), TokenKind.Identifier) { Expression = expression };

    // What '@stored' of a migration keeps (116), which is all that its parentheses hold.
    private static bool ReadKept(TokenStream tokens, List<AnnotationArgument> arguments)
    {
        if (tokens.Current.Kind == TokenKind.RightParen)
        {
            return true;
        }

        if (tokens.ReadExpressionOfColumn() is not { } expression)
        {
            return false;
        }

        arguments.Add(Written(expression));

        return true;
    }

    private static bool StartsList(TokenStream tokens, string? name) =>
        name is AnnotationCatalog.Roles or AnnotationCatalog.Command or AnnotationCatalog.Force
        && tokens.Current.Kind == TokenKind.LeftParen;

    // The values in the parentheses of 'to: ("a", "b")'.
    private static AnnotationArgument? ReadList(TokenStream tokens, string? name)
    {
        tokens.Advance();
        var values = new List<AnnotationArgument>();

        while (tokens.Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            if (tokens.IsAtCursor)
            {
                return new AnnotationArgument(name, string.Empty, TokenKind.Cursor)
                {
                    Listed = new EquatableArray<AnnotationArgument>([.. values]),
                };
            }

            if (ReadValue(tokens, name: null) is not { } value)
            {
                return null;
            }

            values.Add(value);

            if (!tokens.Accept(TokenKind.Comma))
            {
                break;
            }
        }

        if (tokens.IsAtCursor)
        {
            return new AnnotationArgument(name, string.Empty, TokenKind.Cursor)
            {
                Listed = new EquatableArray<AnnotationArgument>([.. values]),
                ExpectsClosing = true,
            };
        }

        return tokens.Expect(TokenKind.RightParen, $"')' to close the list of '{name}:'")
            ? new AnnotationArgument(name, string.Empty, TokenKind.LeftParen)
            {
                Listed = new EquatableArray<AnnotationArgument>([.. values]),
            }
            : null;
    }

    private static List<Annotation> ReadAt(TokenStream tokens, OldRuleSite site)
    {
        var outer = tokens.OldRuleSite;
        tokens.OldRuleSite = site;

        try
        {
            return Read(tokens);
        }
        finally
        {
            tokens.OldRuleSite = outer;
        }
    }

    public static bool StartsAnnotation(Token token) =>
        token.Kind == TokenKind.Parameter
        || token is { Kind: TokenKind.Unknown or TokenKind.Cursor, Text: "@" };

    // The annotation or rule whose name is asked for: what is written after that name is read past.
    private static Annotation ReadAsked(
        TokenStream tokens,
        Token at,
        AnnotationCursor cursor,
        bool isRule = false
    )
    {
        if (tokens.Accept(TokenKind.LeftParen))
        {
            tokens.SkipPastClosingParenthesis(tokens.Position);
        }

        return new Annotation(
            string.Empty,
            new EquatableArray<AnnotationArgument>([]),
            Check: null,
            isRule ? string.Empty : "@",
            tokens.LocationOf(at),
            EndsInComma: false,
            IsMalformed: true
        )
        {
            Cursor = cursor,
            IsRule = isRule,
            IsLeftOutsideRules = RuleNaming.IsLeftOutsideRules(tokens, string.Empty),
        };
    }

    private static bool NamesAnnotation(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && tokens.Peek.Kind != TokenKind.Colon
        && (
            tokens.Peek.Kind == TokenKind.DoubleColon
            || AnnotationCatalog.Find(tokens.Current.Text) is not null
            || RemovedAnnotationNames.Is(tokens.Current.Text)
        );

    // The name alone, without the '@' that the token spans.
    private static Token NameOf(Token at) =>
        at with
        {
            Kind = TokenKind.Identifier,
            Start = at.Start + 1,
            Length = at.Length - 1,
            Column = at.Column + 1,
        };

    private static Annotation ReadOne(TokenStream tokens, Token at, Token name, bool isRule = false)
    {
        tokens.Said?.Word(name, isRule ? NameKind.Rule : NameKind.Annotation);
        var hasCondition = AnnotationCatalog.Find(name.Text)?.HasCondition == true;
        var prefix = RuleNaming.PrefixOf(tokens, name.Text, isRule);

        if (!tokens.Accept(TokenKind.LeftParen))
        {
            if (hasCondition)
            {
                tokens.Error($"expected '(' after '{prefix}{name.Text}'");
            }

            var hasRemovedTarget = SkipForeignKeyTarget(tokens, name, isRule);

            return new Annotation(
                name.Text,
                new EquatableArray<AnnotationArgument>([]),
                Check: null,
                tokens.TextFrom(at),
                tokens.LocationOf(name),
                EndsInComma: false,
                IsMalformed: hasCondition
            )
            {
                IsRule = isRule,
                IsLeftOutsideRules = RuleNaming.IsLeftOutsideRules(tokens, name.Text),
                HasRemovedTarget = hasRemovedTarget,
            };
        }

        return ReadParenthesized(tokens, at, name, hasCondition, isRule, prefix);
    }

    private static Annotation ReadParenthesized(
        TokenStream tokens,
        Token at,
        Token name,
        bool hasCondition,
        bool isRule,
        string prefix
    )
    {
        var opened = tokens.Position;
        tokens.Asked?.StartCapture();

        try
        {
            var body = ReadParenthesizedBody(tokens, name, hasCondition, isRule, prefix, opened);
            var captured = tokens.Asked?.EndCapture();

            var annotation = new Annotation(
                name.Text,
                body.Arguments,
                body.Condition.Expression,
                tokens.TextFrom(at),
                tokens.LocationOf(name),
                body.EndsInComma,
                body.IsMalformed
            )
            {
                HasQuotedCondition = body.Condition.Text is not null,
                Cursor = body.Cursor,
                ModuleWritten = body.ModuleWritten,
                OtherMembers =
                    body.Cursor == AnnotationCursor.Argument
                        ? new EquatableArray<string>([
                            .. MembersBesideCursor.In(tokens.Tokens, opened),
                        ])
                        : new EquatableArray<string>([]),
                IsRule = isRule,
                IsLeftOutsideRules = RuleNaming.IsLeftOutsideRules(tokens, name.Text),
                Captured = captured,
                HasRemovedTarget = body.HasRemovedTarget,
            };

            return body.Condition.Text is { } text && !body.IsMalformed
                ? CheckConditionReader.WithText(tokens, annotation, text, body.Condition)
                : annotation;
        }
        finally
        {
            tokens.Asked?.EndCapture();
        }
    }

    private static ParenthesizedBody ReadParenthesizedBody(
        TokenStream tokens,
        Token name,
        bool hasCondition,
        bool isRule,
        string prefix,
        int opened
    )
    {
        var arguments = new List<AnnotationArgument>();
        var isOfAnIndex = AnnotationCatalog.ReadsAsAnIndex(name.Text);
        var isKept = name.Text == AnnotationCatalog.Stored && tokens.TakesIndexExpressions;

        var condition =
            hasCondition || isOfAnIndex
                ? CheckConditionReader.Read(tokens, name.Text, isRule)
                : WrittenCondition.None;

        var isRead =
            condition.IsRead
            && (
                isKept
                    ? ReadKept(tokens, arguments)
                    : ReadArguments(
                        tokens,
                        arguments,
                        new ArgumentForms(
                            name.Text,
                            name.Text == AnnotationCatalog.Index
                                || RemovedAnnotationNames.TakesDirection(name.Text),
                            isOfAnIndex,
                            isRule
                        ),
                        ref condition
                    )
            );

        // Before what is malformed is skipped, the cursor with it.
        var reachedCursor = tokens.IsAtCursor || tokens.HasCursorSince(opened);

        var cursor =
            !reachedCursor ? AnnotationCursor.None
            : isRead && tokens.IsAtCursor ? AnnotationCursor.AfterArgument
            : CursorIn(tokens, name.Text, condition, isRule);

        var moduleWritten = ModuleWrittenAt(tokens, cursor);

        var endsInComma =
            tokens.Previous.Kind == TokenKind.Comma && tokens.Current.Kind == TokenKind.RightParen;

        var isMalformed =
            !isRead || !tokens.Expect(TokenKind.RightParen, $"')' to close '{prefix}{name.Text}('");

        if (isMalformed)
        {
            tokens.SkipPastClosingParenthesis(opened);
        }

        var hasRemovedTarget = SkipForeignKeyTarget(tokens, name, isRule);

        return new ParenthesizedBody(
            new EquatableArray<AnnotationArgument>([.. arguments]),
            condition,
            endsInComma,
            isMalformed,
            cursor,
            moduleWritten,
            hasRemovedTarget
        );
    }

    // Consumes the '-> Target(…)' tail of a removed '@foreign_key', so that only ORM105 is reported (086).
    private static bool SkipForeignKeyTarget(TokenStream tokens, Token name, bool isRule)
    {
        if (isRule || name.Text != AnnotationCatalog.ForeignKey || !tokens.Accept(TokenKind.Arrow))
        {
            return false;
        }

        if (tokens.Current.Kind == TokenKind.Identifier)
        {
            tokens.AdvanceTypeName();
        }

        if (tokens.Accept(TokenKind.LeftParen))
        {
            tokens.SkipPastClosingParenthesis(tokens.Position);
        }

        return true;
    }

    private static AnnotationCursor CursorIn(
        TokenStream tokens,
        string annotation,
        WrittenCondition condition,
        bool isRule
    ) =>
        !condition.IsRead ? AnnotationCursor.Condition
        : IsAfterSessionPrefix(tokens) && TakesSession(annotation) ? AnnotationCursor.SessionValue
        : IsAfterModule(tokens) && CallsFunctions(annotation, isRule)
            ? AnnotationCursor.ModuleFunction
        : AnnotationCursor.Argument;

    // An index calls a function where it is written over its members (101).
    private static bool CallsFunctions(string annotation, bool isRule) =>
        AnnotationCatalog.Find(annotation)?.CallsFunctions == true
        || (isRule && annotation is (AnnotationCatalog.Index or AnnotationCatalog.Unique));

    private static bool IsAfterSessionPrefix(TokenStream tokens) =>
        tokens.IsAtCursor
        && tokens.Previous.Kind is TokenKind.Dot or TokenKind.DoubleColon
        && tokens.Position >= 2
        && tokens.Tokens[tokens.Position - 2]
            is { Kind: TokenKind.Identifier, Text: SessionExpression.Library };

    private static bool IsAfterModule(TokenStream tokens) =>
        tokens.IsAtCursor
        && tokens.Position >= 2
        && tokens.Tokens[tokens.Position - 2].Kind == TokenKind.Identifier
        && tokens.Previous.Kind == TokenKind.Dot;

    private static string? ModuleWrittenAt(TokenStream tokens, AnnotationCursor cursor) =>
        cursor switch
        {
            AnnotationCursor.ModuleFunction => tokens.Tokens[tokens.Position - 2].Text,
            AnnotationCursor.SessionValue
                when tokens.Position >= 4
                    && tokens.Tokens[tokens.Position - 3].Kind == TokenKind.Dot
                    && tokens.Tokens[tokens.Position - 4].Kind == TokenKind.Identifier => tokens
                .Tokens[tokens.Position - 4]
                .Text,
            _ => null,
        };

    // Of an annotation with a condition, only the condition reads the session, and it is read before.
    private static bool TakesSession(string annotation) =>
        AnnotationCatalog.Find(annotation) is { HasCondition: false, ReadsSession: true };

    // False when an argument could not be read, which is then reported. `where:` of an index is no argument but its
    // condition, which stands among them.
    private static bool ReadArguments(
        TokenStream tokens,
        List<AnnotationArgument> arguments,
        ArgumentForms forms,
        ref WrittenCondition condition
    )
    {
        while (tokens.Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            if (!forms.TakesDirection && tokens.StartsNewLine && tokens.StartsStatement())
            {
                break;
            }

            var name = ReadArgumentName(tokens);

            if (forms.IsOfAnIndex && name == AnnotationArguments.Where)
            {
                condition = ReadWhere(tokens, forms, condition);

                if (!condition.IsRead)
                {
                    return false;
                }
            }
            else if (name is not null && tokens.IsAtCursor)
            {
                // Kept so completion knows the cursor stands at the value of this named argument. A build never has it.
                arguments.Add(new AnnotationArgument(name, string.Empty, TokenKind.Cursor));

                return false;
            }
            else
            {
                if (ReadArgument(tokens, forms, name) is not { } argument)
                {
                    if (name is not null && tokens.IsAtCursor)
                    {
                        tokens.Asked?.Takes(new ExpectedWords([]));
                    }

                    return false;
                }

                arguments.Add(argument);

                if (argument.Kind == TokenKind.Cursor)
                {
                    return false;
                }
            }

            if (!tokens.Accept(TokenKind.Comma))
            {
                break;
            }
        }

        return true;
    }

    // The condition of 'where:' (063); unread once what is wrong is reported.
    private static WrittenCondition ReadWhere(
        TokenStream tokens,
        ArgumentForms forms,
        WrittenCondition already
    )
    {
        if (already.Expression is not null || already.Text is not null)
        {
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            tokens.Error("'where:' is written twice");

            return WrittenCondition.Unread;
        }

        return CheckConditionReader.ReadOfIndex(tokens, forms.Annotation, already, forms.IsRule);
    }

    // One argument with its place; null once what cannot be read is reported.
    private static AnnotationArgument? ReadArgument(
        TokenStream tokens,
        ArgumentForms forms,
        string? name
    )
    {
        var location = tokens.LocationOf(tokens.Current);

        if (forms.IsOfAnIndex && name is AnnotationArguments.Include or AnnotationArguments.Per)
        {
            return ReadNames(tokens, name!, location);
        }

        var definition = AnnotationCatalog.Find(forms.Annotation);
        var takesFunction = definition?.CallsFunctions == true;

        var takesMembers =
            forms.IsOfAnIndex
            || definition?.Constraint is ConstraintKind.Primary or ConstraintKind.Unique;

        var read =
            StartsList(tokens, name) ? ReadList(tokens, name)
            : AsksSessionValue(tokens, takesMembers) ? AskSessionValue(tokens, forms.Annotation)
            : StartsSessionValue(tokens, takesMembers) ? ReadSessionValue(tokens, name)
            : takesFunction && StartsFunctionCall(tokens)
                ? SchemaCallReader.Read(tokens, name, isOfAnIndex: false)
            : forms.TakesCallAsMember && name is null && StartsFunctionCall(tokens)
                ? SchemaCallReader.Read(tokens, name, isOfAnIndex: true)
            : forms.TakesCallAsMember && name is null && StartsExpression(tokens)
                ? ReadExpression(tokens)
            : StartsCall(tokens) ? ReadCall(tokens, name, forms.Annotation, forms.IsRule)
            : takesMembers ? ReadMember(tokens, name)
            : ReadValue(tokens, name);

        if (read is not { } argument)
        {
            return null;
        }

        if (TryReportJsonReadArgument(tokens, forms))
        {
            return null;
        }

        var placed = argument with { Location = location };

        return forms.TakesDirection && name is null && tokens.Current.Kind == TokenKind.Identifier
            ? ReadDirection(tokens, forms, placed)
            : placed;
    }

    // Detects '...["key"]... as Type' in index/unique/@default arguments without misreporting Map/List indexing as Json (089).
    private static bool TryReportJsonReadArgument(TokenStream tokens, ArgumentForms forms)
    {
        if (
            tokens.Current.Kind != TokenKind.LeftBracket
            || (!forms.IsOfAnIndex && forms.Annotation != AnnotationCatalog.Default)
        )
        {
            return false;
        }

        var offset = 0;

        while (tokens.PeekAt(offset).Kind == TokenKind.LeftBracket)
        {
            offset++;
            var depth = 1;

            while (depth > 0)
            {
                var token = tokens.PeekAt(offset);

                if (token.Kind == TokenKind.EndOfFile)
                {
                    return false;
                }

                if (token.Kind == TokenKind.LeftBracket)
                {
                    depth++;
                }
                else if (token.Kind == TokenKind.RightBracket)
                {
                    depth--;
                }

                offset++;
            }
        }

        var asCandidate = tokens.PeekAt(offset);
        var typeCandidate = tokens.PeekAt(offset + 1);

        if (
            asCandidate.Kind != TokenKind.Identifier
            || asCandidate.Text != "as"
            || typeCandidate.Kind != TokenKind.Identifier
        )
        {
            return false;
        }

        var location = tokens.LocationOf(tokens.Current);

        for (var i = 0; i < offset + 2; i++)
        {
            tokens.Advance();
        }

        if (
            forms.TakesDirection
            && tokens.Current.Kind == TokenKind.Identifier
            && tokens.Current.Text is "asc" or "desc"
        )
        {
            tokens.Advance();
        }

        var place =
            forms.Annotation == AnnotationCatalog.Unique ? "a unique constraint"
            : forms.IsOfAnIndex ? "an index"
            : "'@default'";

        tokens.Report(
            DiagnosticDescriptors.JsonValueNotAllowedHere,
            location,
            JsonValueTranslator.Reading,
            place
        );

        return true;
    }

    // 'desc' after a member, and 'asc' after that of an index.
    private static AnnotationArgument? ReadDirection(
        TokenStream tokens,
        ArgumentForms forms,
        AnnotationArgument argument
    )
    {
        var direction = tokens.Current.Text;
        var isOfIndex = forms.Annotation == AnnotationCatalog.Index;

        if (direction != "desc" && !(isOfIndex && direction == "asc"))
        {
            var prefix = RuleNaming.PrefixOf(tokens, forms.Annotation, forms.IsRule);

            tokens.Error(
                isOfIndex
                    ? $"only 'asc' or 'desc' may follow a member of '{prefix}index'"
                    : $"only 'desc' may follow a member of '{prefix}{forms.Annotation}'"
            );

            return null;
        }

        tokens.Advance();

        return argument with
        {
            IsDescending = direction == "desc",
        };
    }

    // 'include: a' or 'include: (a, b)', and 'per:' alike; null once what cannot be read is reported.
    private static AnnotationArgument? ReadNames(
        TokenStream tokens,
        string name,
        LocationInfo location
    )
    {
        if (!tokens.Accept(TokenKind.LeftParen))
        {
            return ReadMember(tokens, name) is { } one ? one with { Location = location } : null;
        }

        var items = new List<AnnotationArgument>();

        do
        {
            if (tokens.IsAtCursor)
            {
                return new AnnotationArgument(name, string.Empty, TokenKind.Cursor)
                {
                    Items = new EquatableArray<AnnotationArgument>([.. items]),
                    Location = location,
                };
            }

            if (tokens.Current.Kind != TokenKind.Identifier)
            {
                tokens.Error("expected the name of a member");

                return null;
            }

            var at = tokens.LocationOf(tokens.Current);

            // A part is read here too, so that what refuses it says why (096).
            if (ReadMember(tokens, name: null) is not { } member)
            {
                return null;
            }

            items.Add(member with { Location = at });
        } while (tokens.Accept(TokenKind.Comma));

        if (tokens.IsAtCursor)
        {
            return new AnnotationArgument(name, string.Empty, TokenKind.Cursor)
            {
                Items = new EquatableArray<AnnotationArgument>([.. items]),
                Location = location,
                ExpectsClosing = true,
            };
        }

        return tokens.Expect(TokenKind.RightParen, $"')' to close '{name}:'")
            ? new AnnotationArgument(name, string.Empty, TokenKind.LeftParen)
            {
                Items = new EquatableArray<AnnotationArgument>([.. items]),
                Location = location,
            }
            : null;
    }

    // A member of a key or of an index, or 'reference.part' (040, 096). Further steps are read too, so that the whole
    // name is refused.
    private static AnnotationArgument? ReadMember(TokenStream tokens, string? name)
    {
        var read = ReadValue(tokens, name);

        if (read is not { Kind: TokenKind.Identifier })
        {
            return read;
        }

        var parts = 0;

        while (tokens.Accept(TokenKind.Dot))
        {
            if (tokens.Current.Kind != TokenKind.Identifier)
            {
                // What follows 'session.' is asked of the annotation, which knows whether it takes it.
                if (tokens.IsAtCursor && !IsAfterSessionPrefix(tokens))
                {
                    tokens.Asked?.Takes(new ExpectedWords([]));
                }

                tokens.Error("expected a member name after '.'");

                return null;
            }

            var part = tokens.Advance();
            parts++;

            read = read with
            {
                Value = PartName.Of(read.Value, part.Text),
                PartLocation = parts == 1 ? tokens.LocationOf(part) : null,
            };
        }

        return read;
    }

    // 'session.' with the name of the value still to be written.
    private static bool AsksSessionValue(TokenStream tokens, bool takesMembers) =>
        !takesMembers
        && (
            tokens.IsKeyword(SessionExpression.Library)
                && tokens.Peek.Kind == TokenKind.Dot
                && tokens.PeekAt(2).Kind == TokenKind.Cursor
            || StartsSessionOfModule(tokens) && tokens.PeekAt(4).Kind == TokenKind.Cursor
        );

    // 'module.session.' (123).
    private static bool StartsSessionOfModule(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && tokens.Peek.Kind == TokenKind.Dot
        && tokens.PeekAt(2) is { Kind: TokenKind.Identifier, Text: SessionExpression.Library }
        && tokens.PeekAt(3).Kind == TokenKind.Dot;

    private static AnnotationArgument? AskSessionValue(TokenStream tokens, string annotation)
    {
        while (!tokens.IsAtCursor)
        {
            tokens.Advance();
        }

        if (!TakesSession(annotation))
        {
            tokens.Asked?.Takes(new ExpectedWords([]));
        }

        tokens.Error("expected the name of a session value");

        return null;
    }

    // 'session.name' (041, 105) or 'module.session.name' (123), which have no parentheses.
    private static AnnotationArgument ReadSessionValue(TokenStream tokens, string? name)
    {
        if (StartsSessionOfModule(tokens))
        {
            var module = tokens.Advance();
            tokens.Advance();
            tokens.Advance();
            tokens.Advance();
            var valueOfModule = tokens.Advance();
            tokens.Said?.SessionValue(module, valueOfModule);

            return new AnnotationArgument(
                name,
                SessionName.InModule(module.Text, valueOfModule.Text).Written,
                TokenKind.DoubleColon
            );
        }

        var session = tokens.Advance();
        var usesColons = tokens.Advance().Kind == TokenKind.DoubleColon;
        var value = tokens.Advance();

        var written = SessionExpression.Prefix + value.Text;
        tokens.Said?.SessionValue(value);

        if (usesColons)
        {
            tokens.Report(
                new OldForm(
                    tokens.LocationBetween(session, value),
                    $"{session.Text}::{value.Text}",
                    written
                ).Problem()
            );
        }

        return new AnnotationArgument(name, written, TokenKind.DoubleColon);
    }

    public static bool StartsCall(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && (
            tokens.Peek.Kind is TokenKind.DoubleColon or TokenKind.LeftParen
            || StartsQualifiedCallOfTheLanguage(tokens)
        );

    // 'std.name('.
    private static bool StartsQualifiedCallOfTheLanguage(TokenStream tokens) =>
        tokens.IsKeyword(LanguageFunctions.Library)
        && tokens.Peek.Kind == TokenKind.Dot
        && tokens.PeekAt(2).Kind == TokenKind.Identifier
        && tokens.PeekAt(3).Kind == TokenKind.LeftParen;

    /// <summary>Whether <c>std::</c>, which was removed (105), starts here.</summary>
    public static bool StartsLibraryCall(TokenStream tokens) =>
        tokens.Peek.Kind == TokenKind.DoubleColon
        && tokens.Current is { Kind: TokenKind.Identifier, Text: var library }
        && library == LanguageFunctions.Library;

    // After 'session.' stands the name of a value, though it is not written yet.
    private static bool StartsFunctionCall(TokenStream tokens) =>
        StartsCallOfModule(tokens)
            && !(
                tokens.IsKeyword(SessionExpression.Library)
                && tokens.PeekAt(2).Kind == TokenKind.Cursor
            )
        || StartsCall(tokens)
            && !StartsLibraryCall(tokens)
            && !(
                tokens.IsKeyword(SessionExpression.Library)
                && tokens.Peek.Kind == TokenKind.DoubleColon
            );

    // 'module.name(' (049), or 'module.' where a completion is asked for.
    private static bool StartsCallOfModule(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        && tokens.Peek.Kind == TokenKind.Dot
        && (
            tokens.PeekAt(2).Kind == TokenKind.Cursor
            || tokens.PeekAt(2).Kind == TokenKind.Identifier
                && tokens.PeekAt(3).Kind == TokenKind.LeftParen
        );

    // Without a '(' it is a value of the session, and 'session.name()' is a call of no library. Where members are named,
    // 'session.name' is a part of a member.
    private static bool StartsSessionValue(TokenStream tokens, bool takesMembers) =>
        !takesMembers
            && StartsSessionOfModule(tokens)
            && tokens.PeekAt(4).Kind == TokenKind.Identifier
            && tokens.PeekAt(5).Kind != TokenKind.LeftParen
        || tokens.IsKeyword(SessionExpression.Library)
            && (
                tokens.Peek.Kind == TokenKind.DoubleColon
                || (tokens.Peek.Kind == TokenKind.Dot && !takesMembers)
            )
            && tokens.PeekAt(2).Kind == TokenKind.Identifier
            && tokens.PeekAt(3).Kind != TokenKind.LeftParen;

    /// <summary>
    /// Reads <c>now()</c>, and <c>std::name()</c>, which was removed (105), an argument of <paramref name="annotation"/>;
    /// null outside of one, where only a call of the library is read. That only a default takes the clock is said of the
    /// arguments as a whole.
    /// </summary>
    public static AnnotationArgument? ReadCall(
        TokenStream tokens,
        string? name,
        string? annotation = null,
        bool isRule = false
    )
    {
        if (
            tokens.Peek.Kind == TokenKind.LeftParen
            && tokens.PeekAt(2).Kind == TokenKind.RightParen
            && tokens.IsKeyword(LanguageFunctions.Now.Name)
        )
        {
            tokens.Said?.Word(tokens.Current, NameKind.Function);
            tokens.Advance();
            tokens.Advance();
            tokens.Advance();

            return new AnnotationArgument(name, MemberDefault.Clock, TokenKind.DoubleColon);
        }

        if (StartsQualifiedCallOfTheLanguage(tokens))
        {
            return SchemaCallReader.Read(tokens, name, isOfAnIndex: false);
        }

        if (tokens.Peek.Kind == TokenKind.LeftParen)
        {
            return RefuseDatabaseCall(
                tokens,
                tokens.Current,
                tokens.Current.Text,
                annotation,
                isRule
            );
        }

        var library = tokens.Advance();
        tokens.Advance();

        tokens.Said?.Word(
            tokens.LocationBetween(library, tokens.Current),
            library.Text + "::" + tokens.Current.Text,
            NameKind.Function
        );

        if (
            library.Text != LanguageFunctions.Library
            && tokens.Current.Kind == TokenKind.Identifier
        )
        {
            return RefuseDatabaseCall(
                tokens,
                library,
                library.Text + "::" + tokens.Current.Text,
                annotation,
                isRule
            );
        }

        // After 'session.' nothing else may be written, and nothing at all where the session is not read.
        // After any other '<ident>::' inside an annotation that calls no functions, nothing may be written either.
        if (tokens.IsAtCursor)
        {
            var completesHere =
                library.Text == SessionExpression.Library
                    ? annotation is not null && TakesSession(annotation)
                    : library.Text == LanguageFunctions.Library
                        && annotation is not null
                        && AnnotationCatalog.Find(annotation)?.CallsFunctions == true;

            if (!completesHere)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            tokens.Error("expected the name of a function of the language after 'std::'");

            return null;
        }

        var called = tokens.Advance();

        if (!tokens.Expect(TokenKind.LeftParen, "'(' after the name of the function"))
        {
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            return null;
        }

        var close = tokens.Current;

        if (!tokens.Expect(TokenKind.RightParen, "')' to close the call"))
        {
            if (tokens.IsAtCursor)
            {
                tokens.Asked?.Takes(new ExpectedWords([]));
            }

            return null;
        }

        var location = tokens.LocationBetween(library, close);

        if (called.Text != LanguageFunctions.Now.Name)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidOperand,
                location,
                LanguageFunctions.Unknown(called.Text)
            );

            return null;
        }

        tokens.Report(
            new OldForm(
                location,
                $"{library.Text}::{called.Text}()",
                // Another file of the module may declare a 'now', and this is right with it and without it.
                LanguageFunctions.Now.Qualified + "()"
            ).Problem()
        );

        return new AnnotationArgument(name, MemberDefault.Clock, TokenKind.DoubleColon);
    }

    // A function of the database (042) is what '@default' alone takes (066), and a value of the session has no '()'.
    private static AnnotationArgument? RefuseDatabaseCall(
        TokenStream tokens,
        Token at,
        string written,
        string? annotation,
        bool isRule
    )
    {
        tokens.Report(
            DiagnosticDescriptors.FunctionNotCalledHere,
            tokens.LocationOf(at),
            written,
            RuleNaming.Quoted(tokens, annotation ?? string.Empty, isRule),
            ReasonsOfNoCall.MayChange
        );

        return null;
    }

    private static string? ReadArgumentName(TokenStream tokens)
    {
        if (tokens.Current.Kind != TokenKind.Identifier || tokens.Peek.Kind != TokenKind.Colon)
        {
            return null;
        }

        tokens.Said?.Word(tokens.Current, NameKind.ArgumentName);
        var name = tokens.Advance().Text;
        tokens.Advance();

        return name;
    }

    private readonly record struct ParenthesizedBody(
        EquatableArray<AnnotationArgument> Arguments,
        WrittenCondition Condition,
        bool EndsInComma,
        bool IsMalformed,
        AnnotationCursor Cursor,
        string? ModuleWritten,
        bool HasRemovedTarget
    );
}

/// <summary>What the arguments of an annotation may be written as.</summary>
/// <param name="Annotation">Its name.</param>
/// <param name="TakesDirection">Whether <c>desc</c> may follow one.</param>
/// <param name="IsOfAnIndex">Whether <c>where:</c> and <c>include:</c> are read as they are in an index.</param>
/// <param name="IsRule">Whether it is an unprefixed rule inside <c>rules</c> or <c>alter entity</c> (085).</param>
internal readonly record struct ArgumentForms(
    string Annotation,
    bool TakesDirection,
    bool IsOfAnIndex,
    bool IsRule = false
)
{
    /// <summary>Whether a function of the database may be called where a member stands (101).</summary>
    public bool TakesCallAsMember =>
        IsOfAnIndex && IsRule && Annotation != AnnotationCatalog.NoOverlap;
}
