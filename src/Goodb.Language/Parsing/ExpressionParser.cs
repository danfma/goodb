using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Parses the expressions of units and of <c>check</c> (016 FR-001 to FR-008, 025 FR-001). From the tightest:
/// <c>.name(…)</c>, <c>! -</c>, <c>* / %</c>, <c>+ -</c>, comparison, <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>,
/// <c>?:</c>. Comparisons do not chain. The expression ends at the first token that cannot continue it, which the
/// caller reads next. A <c>check</c> has no calls, <c>like</c> or <c>?:</c>, so <paramref name="inCheck"/>
/// says so. It alone has <c>&amp; |</c>, which bind between comparison and <c>+ -</c> as in both databases, and
/// the prefixes <c>~</c> and <c>+</c>.
/// <para>
/// What reads an expression afterwards recurses over its tree, and a stack overflow takes the compiler down, so here
/// how deep an expression nests and how long its chains are is limited, for every place that reads one.
/// </para>
/// </summary>
internal sealed class ExpressionParser(
    string filePath,
    IReadOnlyList<Token> tokens,
    int position,
    List<DiagnosticInfo> diagnostics,
    System.Func<string, string> decodeText,
    ICollection<string> parameterNames,
    bool inCheck,
    SubqueryParser? parseSubquery = null,
    NamesInScope? names = null,
    int nesting = 0,
    ParserNames? said = null,
    string checkedBy = "'@check'",
    AskedCursor? cursor = null,
    bool conditionReadsSession = false,
    ModuleQualifications? qualifications = null,
    ExpectedNull? assignedNull = null,
    bool readsNow = false,
    ICollection<string>? recordNames = null
)
{
    // Parentheses, signs, '?:', '??' and the arguments of a method: each level takes a dozen frames of the stack.
    private const int MaxNesting = 128;

    // A chain such as 'a && b && c' is one level of the tree per link. SQLite refuses a tree deeper than 1000, and what
    // is written around an expression adds levels of its own.
    public const int MaxHeight = 512;

    /// <summary>The members after the alias in a path such as <c>a.writer.name</c>, each of which is a join.</summary>
    public const int MaxPathMembers = 32;

    private readonly int _start = position;

    // What each removed form that was read is written as now (105), by its tokens, for the one written around it.
    private readonly List<(int Start, int End, string Text)> _newTexts = [];

    // A query in parentheses is read by the parser of units, which starts another of these: what nests is counted
    // from the parser around it.
    private int _nesting = nesting;

    // Open '(' or '[' inside this expression (Rule 4): while non-zero (or in a check), a new line ends nothing.
    private int _delimiterDepth;

    // The aggregate function whose argument starts at a token, for the one who asks after a '.' of it.
    private (AggregateKind Kind, int Start)? _aggregate;

    // What the argument that starts at the cursor is looked for in, for the one who asks there.
    private SearchedCollection? _searched;

    // What the function of the language takes where the cursor stands, for the one who asks there.
    private string? _argumentType;

    // What stands before the '+' or the '-' that the next value follows, and where that one starts.
    private (int Start, Expression? Left) _addedTo;

    // What stands before the 'in' that the cursor follows.
    private Expression? _soughtBefore;

    // Whether a query was refused where none may be: what is around it is read on, and the expression is none.
    private bool _hasRefusedQuery;

    // Where the side of a comparison that is read starts, and the side before it, for the one who asks there.
    private (int Start, Expression? Left) _side;

    /// <summary>The member that the expression is assigned to, for the one who asks where it starts.</summary>
    public AssignedMember? AssignedTo { get; init; }

    /// <summary>Whether a new parameter of the unit could not have a name, for a message that shows one.</summary>
    public System.Func<string, bool> IsTakenForParameter { get; init; } = _ => false;

    /// <summary>
    /// Whether what is around the expression gives something the name, beside the names of a query: the row that a command
    /// writes, the item of its list or a value of <c>with</c>. Such a name comes before a module (123).
    /// </summary>
    public System.Func<string, bool> IsNameAround { get; init; } = _ => false;

    /// <summary>What the place of the expression says of it, for the one who asks inside it.</summary>
    public ExpressionPlace Place { get; init; } = ExpressionPlace.Any;

    /// <summary>What the names of types mean in the module, for the type after <c>as</c> (092).</summary>
    public ModuleNames TypeNames { get; init; } = ModuleNames.None;

    /// <summary>Whether a condition of a schema calls the functions of a text (124), as a check does.</summary>
    public bool TakesFunctionsInCheck { get; init; }

    /// <summary>What <see cref="TokenStream.DeclaresFunction"/> says, for the functions of a check.</summary>
    public System.Func<string, bool>? DeclaresFunction { get; init; }

    /// <summary>
    /// Whether a name that is none of the query may be a module where the call of a function follows it: the modules of the
    /// project are not known where a migration is read.
    /// </summary>
    public bool TakesUnknownModules { get; init; }

    /// <summary>
    /// Whether a migration is read, whose functions another file may have created: a removed form is told with
    /// <c>std.</c>, which is right with them and without them (105).
    /// </summary>
    public bool IsOfAMigration { get; init; }

    /// <summary>Told of a type after <c>as</c> that is broken where it is declared, which is said there alone.</summary>
    public System.Action? OnBrokenType { get; init; }

    /// <summary>Told of a form that was removed (105) and that is reported here: what is around it is read on.</summary>
    public System.Action? OnRemovedForm { get; init; }

    /// <summary>When set, a subquery in parentheses or inline aggregate query reports this refusal.</summary>
    public NestedQueryRefusal? NestedQueryRefusal { get; init; }

    /// <summary>
    /// Where an inline aggregate query is refused when <see cref="NestedQueryRefusal"/> is unset and subqueries are not
    /// allowed outside a check (for example, <c>"a 'mutation'"</c>).
    /// </summary>
    public string? AggregateRefusalPlace { get; init; }

    /// <summary>The end of the message of that refusal, which says where aggregates are written.</summary>
    public string AggregateRefusalReason { get; init; } = AggregateRefusal.OutsideAQuery;

    /// <summary>
    /// What reads the query of one of <see cref="AggregatesOfWrite"/>, where no other query may be: in the <c>where</c> of
    /// a write (104), and in the <c>set</c> of an update (112).
    /// </summary>
    public SubqueryParser? ParseQueryOfWrite { get; init; }

    /// <summary>The aggregates that take such a query.</summary>
    public IReadOnlyList<AggregateKind> AggregatesOfWrite { get; init; } = [];

    /// <summary>Whether a value of the session may be read here, for the one who asks; the body of a function has none.</summary>
    public bool HasSession { get; init; } = true;

    /// <summary>The index of the first token after what was parsed.</summary>
    public int Position { get; private set; } = position;

    private Token Current => tokens[Position];

    private Token Next => tokens[System.Math.Min(Position + 1, tokens.Count - 1)];

    private bool InDelimiters => inCheck || _delimiterDepth > 0;

    private string ReasonOfDatabaseCall =>
        TakesFunctionsInCheck ? ReasonsOfNoCall.NotTakenInCheck : ReasonsOfNoCall.MayChange;

    /// <summary>Returns the expression, or <see langword="null"/> after reporting why there is none.</summary>
    public Expression? Parse() => Bounded(ParseWhole);

    /// <summary>
    /// The call that is a command by itself (110), up to its <c>)</c>; null where there is none, which was reported unless
    /// what stands there is read as something else.
    /// </summary>
    public FunctionExpression? ParseCall() => Bounded(ParseWordOrName) as FunctionExpression;

    private Expression? Bounded(System.Func<Expression?> parse)
    {
        var start = Current;
        var expression = parse();

        if (_hasRefusedQuery)
        {
            return null;
        }

        // What is written around a chain adds levels to it that no link counts.
        return expression is null || expression.Height() <= MaxHeight ? expression : TooHigh(start);
    }

    /// <summary>
    /// The value that <c>member ??= …</c> assigns: <c>member ?? fallback</c>, where the fallback is all that follows, read
    /// as in parentheses.
    /// </summary>
    public Expression? ParseCoalescedValue(Expression member, LocationInfo location) =>
        Bounded(() => Coalesced(member, ParseOtherChoice(), location));

    private Expression? ParseWhole() => inCheck ? ParseCoalesce() : ParseChoice(isWholeValue: true);

    private Expression? TooHigh(Token at) =>
        Fail(
            at,
            $"the chain of operations is too long: an expression is at most {MaxHeight} levels deep"
        );

    // 'isWholeValue' is that of the expression as a whole and of the branches of its '?:', where a 'null' is offered to who
    // assigns the value (052). It is read in any branch (113).
    private Expression? ParseChoice(bool isWholeValue = false)
    {
        var condition = ParseCoalesce();

        if (condition is null || Current.Kind != TokenKind.Question)
        {
            return condition;
        }

        var location = Take();
        var then = ParseBranch(isWholeValue, isLast: false);

        if (then is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.Colon)
        {
            return Fail(
                Current,
                $"expected ':' and the other value but found '{Describe(Current)}'"
            );
        }

        Position++;
        var otherwise = ParseBranch(isWholeValue, isLast: true);

        return otherwise is null
            ? null
            : new ChoiceExpression(condition, then, otherwise, location);
    }

    // Apart, so that nothing is allocated to read a branch.
    private Expression? ParseWholeChoice() => ParseChoice(isWholeValue: true);

    private Expression? ParseOtherChoice() => ParseChoice();

    // A branch may be the word 'null', alone (052, 113).
    private Expression? ParseBranch(bool isWholeValue, bool isLast)
    {
        if (isWholeValue && assignedNull is not null && Current.Kind == TokenKind.Cursor)
        {
            cursor?.Expects(assignedNull);
        }

        // The first value is followed by ':' alone; the other ends as a value does, or by the ':' of a '?:' around it.
        var isNull =
            IsWord("null")
            && (Next.Kind == TokenKind.Colon || isLast && ValueEnd.IsAfter(tokens, Position));

        return isNull ? new NullExpression(Take())
            : isWholeValue ? Nested(ParseWholeChoice)
            : Nested(ParseOtherChoice);
    }

    private Expression? ParseCoalesce()
    {
        var left = ParseOr();

        if (left is null || Current.Kind != TokenKind.QuestionQuestion)
        {
            return left;
        }

        var location = Take();
        var right = Nested(ParseCoalesce);

        return right is null ? null : new CoalesceExpression(left, right, location);
    }

    private Expression? ParseOr()
    {
        var left = ParseAnd();

        var chain = 0;

        while (left is not null && Current.Kind == TokenKind.PipePipe)
        {
            var location = Take();
            var right = ParseAnd();

            left = right is null
                ? null
                : Link(new LogicalExpression(LogicalOperator.Or, left, right, location), ref chain);
        }

        return left;
    }

    private Expression? ParseAnd()
    {
        var left = ParseComparison();

        var chain = 0;

        while (left is not null && Current.Kind == TokenKind.AmpAmp)
        {
            var location = Take();
            var right = ParseComparison();

            left = right is null
                ? null
                : Link(
                    new LogicalExpression(LogicalOperator.And, left, right, location),
                    ref chain
                );
        }

        return left;
    }

    private Expression? ParseComparison()
    {
        var start = Current;
        _side = (Position, null);
        var left = ParseOperand();

        if (left is null)
        {
            return null;
        }

        if (left is NotExpression && StartsTest())
        {
            return Fail(
                start,
                "'!' before a comparison is ambiguous; write '!(a == b)' or '(!a) == b'"
            );
        }

        if (StartsNullTest())
        {
            return ParseNullTest(left);
        }

        if (StartsMembership())
        {
            return ParseMembership(left);
        }

        if (StartsLike())
        {
            return ParseLike(left);
        }

        if (OperatorAt(Current) is not { } comparison)
        {
            return ReportAfterOperand(left);
        }

        var operatorToken = Current;
        Position++;

        if (IsWord("null"))
        {
            var replacement = comparison == ComparisonOperator.NotEqual ? "is not null" : "is null";

            return Fail(
                operatorToken,
                $"'{operatorToken.Text} null' does not test for a missing value; write '{replacement}'"
            );
        }

        var rightStart = Current;
        _side = (Position, left);
        var right = ParseOperand();

        if (right is null)
        {
            return null;
        }

        if (right is NotExpression)
        {
            return Fail(rightStart, "'!' inside a comparison is ambiguous; write '(!a)'");
        }

        if (StartsTest())
        {
            return Fail(Current, "comparisons do not chain; add parentheses");
        }

        var result = new ComparisonExpression(
            left,
            comparison,
            right,
            TokenLocation.Of(filePath, operatorToken)
        );

        return ReportAfterOperand(result);
    }

    private Expression? ParseMembershipOfMember(
        Expression sought,
        LocationInfo location,
        bool negated
    )
    {
        var start = Current;

        if (ParseOperand() is not { } collection)
        {
            return null;
        }

        if (collection is not NameExpression)
        {
            return Fail(start, "'in' takes a list, or a member that is a collection of values");
        }

        // The parentheses that 'in' asks for are none of the SQL where that is one value without them.
        var written = sought.Unwrapped is CoalesceExpression or ChoiceExpression
            ? sought.Unwrapped
            : sought;

        var contains = new CallExpression(
            collection,
            "Contains",
            new EquatableArray<Expression>([written]),
            location
        )
        {
            IsMembership = true,
        };

        return ReportAfterMembership(negated ? new NotExpression(contains, location) : contains);
    }

    private Expression? ParseNullTest(Expression operand)
    {
        var location = Take();
        var negated = IsWord("not");

        if (negated)
        {
            Position++;
        }

        if (Current.Kind == TokenKind.Cursor)
        {
            cursor?.Takes(new ExpectedWords(negated ? ["null"] : ["null", "not"]));
        }

        if (!IsWord("null"))
        {
            return Fail(Current, "'is' is followed by 'null' or 'not null'");
        }

        Position++;

        return ReportAfterOperand(new NullTestExpression(operand, negated, location));
    }

    private Expression? ParseLike(Expression operand)
    {
        var location = Take();
        var pattern = ParseAdditive();

        if (pattern is null)
        {
            return null;
        }

        return StartsTest()
            ? Fail(Current, "comparisons do not chain; add parentheses")
            : ReportAfterOperand(new LikeExpression(operand, pattern, location));
    }

    private Expression? ParseMembership(Expression operand)
    {
        var negated = IsWord("not");
        var location = Take();

        if (negated)
        {
            Position++;
        }

        // 'x in row.member' asks a collection of values (037) as 'row.member.Contains(x)' does.
        if (
            !inCheck
            && Current.Kind == TokenKind.Identifier
            && Next.Kind is TokenKind.Dot or TokenKind.QuestionDot
        )
        {
            return ParseMembershipOfMember(operand, location, negated);
        }

        if (Current.Kind == TokenKind.Cursor)
        {
            if (inCheck)
            {
                cursor?.Takes(new ExpectedWords([]));

                return Fail(Current, "expected '[' to start a list of literals");
            }

            _soughtBefore = negated ? null : operand;

            return ParsePrimary();
        }

        // A 'check' takes no parameter; in a unit, a name alone after 'in' can only be one.
        if (Current.Kind == TokenKind.Parameter || (!inCheck && StartsName()))
        {
            var name = Current.Text;
            said?.Use(Current, names);
            var parameter = new ParameterExpression(name, Take());

            return ReportAfterMembership(
                new MembershipExpression(operand, parameter, default, negated, location)
            );
        }

        return ParseList(negated) is { } items
            ? ReportAfterMembership(
                new MembershipExpression(operand, null, items, negated, location)
            )
            : null;
    }

    private EquatableArray<LiteralExpression>? ParseList(bool negated)
    {
        if (Current.Kind != TokenKind.LeftBracket)
        {
            if (WritesQuery())
            {
                Fail(Current, QueryAfterIn(negated));
                return null;
            }

            Fail(Current, "'in' takes a list in brackets, such as '[1, 2]', or a list parameter");
            return null;
        }

        Position++;

        var items = InsideDelimiters(ReadListItems);

        if (items is null)
        {
            return null;
        }

        Position++;

        return new EquatableArray<LiteralExpression>([.. items]);
    }

    // Whether a query in parentheses begins here, where 'any' over one may be written (112).
    private bool WritesQuery() =>
        QueryReaderOf(AggregateKind.Any) is not null
        && Current.Kind == TokenKind.LeftParen
        && Next is { Kind: TokenKind.Identifier, Text: "from" };

    private static string QueryAfterIn(bool negated)
    {
        var (word, any) = negated ? ("not in", "!any") : ("in", "any");

        return $"'{word}' takes no query; write '{any}(from …)', as in "
            + $"'{any}(from x in (from b in Book … take 10 select b {{ id }}) where x.id == m.id)' for 'm.id {word} (from b in Book … take 10 select b.id)'";
    }

    // The cursor, a parenthesis, or the start of a call or of a qualified name.
    private bool StartsNoLiteral() =>
        Current.Kind is TokenKind.Cursor or TokenKind.LeftParen
        || (
            Current.Kind == TokenKind.Identifier
            && (
                Next.Kind is TokenKind.DoubleColon or TokenKind.LeftParen
                || AsksSessionValue()
                || StartsSessionOfModule(TokenKind.Cursor)
                || StartsSessionOfModule(TokenKind.Identifier)
            )
        );

    // Whether the cursor is in the list that holds the token at `from`. A list that is not closed stops at what ends the
    // body, at a ')' that it did not open, and where a new item begins.
    private bool CursorInBracketList(int from)
    {
        if (cursor is null)
        {
            return false;
        }

        var brackets = 0;
        var parentheses = 0;

        for (var i = from; i < tokens.Count; i++)
        {
            if (StartsNextItem(i, parentheses > 0))
            {
                return false;
            }

            switch (tokens[i].Kind)
            {
                case TokenKind.Cursor:
                    return true;
                case TokenKind.LeftBracket:
                    brackets++;

                    break;
                case TokenKind.RightBracket when brackets > 0:
                    brackets--;

                    break;
                case TokenKind.LeftParen:
                    parentheses++;

                    break;
                case TokenKind.RightParen when parentheses > 0:
                    parentheses--;

                    break;
                case TokenKind.RightBracket
                or TokenKind.RightParen
                or TokenKind.Semicolon
                or TokenKind.RightBrace
                or TokenKind.EndOfFile:
                    return false;
            }
        }

        return false;
    }

    // A list may take several lines, and a new line ends an item (090). The list goes on after its '[' or a ',', and in
    // parentheses, unless the line assigns or declares; after anything else, a line that starts with a name is not of it.
    private bool StartsNextItem(int index, bool inParentheses)
    {
        if (
            index == 0
            || tokens[index].Kind != TokenKind.Identifier
            || tokens[index].Text is "true" or "false" or "null"
            || !ItemEnd.IsNewLine(tokens[index - 1], tokens[index])
        )
        {
            return false;
        }

        var goesOn =
            inParentheses || tokens[index - 1].Kind is TokenKind.LeftBracket or TokenKind.Comma;

        return !goesOn
            || StartsAssignment(index)
            || SchemaStatementBoundary.Instance.StartsStatement(tokens, index, out _);
    }

    // 'name =' or a path to a member, as 'o.name =', with any operator of an assignment.
    private bool StartsAssignment(int index)
    {
        var at = index + 1;

        while (at + 1 < tokens.Count && tokens[at].Kind == TokenKind.Dot)
        {
            at += 2;
        }

        return at < tokens.Count
            && tokens[at].Kind
                is TokenKind.Equals
                    or TokenKind.PlusEquals
                    or TokenKind.MinusEquals
                    or TokenKind.QuestionQuestionEquals;
    }

    private Expression? ReportAfterMembership(Expression expression) =>
        StartsTest()
            ? Fail(Current, "comparisons do not chain; add parentheses")
            : ReportAfterOperand(expression);

    // What may follow is '&&', '||', ')' or the next clause; the other spellings people try get their replacement.
    private Expression? ReportAfterOperand(Expression expression)
    {
        // 'or where' is the next clause (102), and the text may end after its first word.
        if (IsWord("or") && (Next.Text == "where" || Next.Kind == TokenKind.EndOfFile))
        {
            return expression;
        }

        if ((IsWord("and") || IsWord("or")) && !StartsNewLineField())
        {
            return Removed(
                $"keyword connective '{Current.Text}' was removed; use '&&' (and) or '||' (or)"
            );
        }

        if (Current.Kind == TokenKind.Equals)
        {
            return Removed("single '=' is assignment; use '==' for equality comparison");
        }

        if (JoinedOperator() is { } spelling)
        {
            return Removed($"'{Current.Text}' is not a word of the language; write '{spelling}'");
        }

        return expression;
    }

    // 016 FR-025: an operator written joined. Before '=' or '.', the word names what follows the expression.
    private string? JoinedOperator()
    {
        if (Current.Kind != TokenKind.Identifier || Next.Kind is TokenKind.Equals or TokenKind.Dot)
        {
            return null;
        }

        return Current.Text.ToLowerInvariant() switch
        {
            "notin" => "not in",
            "isnull" => "is null",
            "isnot" => "is not",
            "isnotnull" => "is not null",
            _ => null,
        };
    }

    // One side of a comparison.
    private Expression? ParseOperand()
    {
        var left = ParseAdditive();

        var chain = 0;

        while (inCheck && left is not null && Current.Kind is TokenKind.Amp or TokenKind.Pipe)
        {
            var operation = Current.Kind == TokenKind.Amp ? BitOperator.And : BitOperator.Or;
            var location = Take();
            var right = ParseAdditive();

            left = right is null
                ? null
                : Link(new BitExpression(left, operation, right, location), ref chain);
        }

        return left;
    }

    private Expression? ParseAdditive()
    {
        var left = ParseMultiplicative();

        var chain = 0;

        while (left is not null && AdditiveAt(Current) is { } operation)
        {
            var location = Take();
            _addedTo = (Position, left);
            var right = ParseMultiplicative();

            left = right is null
                ? null
                : Link(new ArithmeticExpression(left, operation, right, location), ref chain);
        }

        return left;
    }

    private Expression? ParseMultiplicative()
    {
        var left = ParseUnary();

        var chain = 0;

        while (left is not null && MultiplicativeAt(Current) is { } operation)
        {
            var location = Take();
            var right = ParseUnary();

            left = right is null
                ? null
                : Link(new ArithmeticExpression(left, operation, right, location), ref chain);
        }

        return left;
    }

    private Expression? ParseUnary()
    {
        // '- 1' is a literal, which ParsePrimary reads.
        if (inCheck && Current.Kind is TokenKind.Tilde or TokenKind.Plus)
        {
            var operation =
                Current.Kind == TokenKind.Tilde ? PrefixOperator.Complement : PrefixOperator.Plus;

            var location = Take();
            var prefixed = Nested(ParseUnary);

            return prefixed is null ? null : new PrefixExpression(operation, prefixed, location);
        }

        if (Current.Kind == TokenKind.Minus && !Next.IsNumber)
        {
            var location = Take();
            var negated = Nested(ParseUnary);

            return negated is null ? null : new NegationExpression(negated, location);
        }

        if (Current.Kind != TokenKind.Bang)
        {
            return ParsePostfix();
        }

        var bang = Current;
        Position++;
        var isParameter = parameterNames.Contains(Current.Text) && Next.Kind != TokenKind.LeftParen;

        if (
            isParameter
            || Current.Kind is not (TokenKind.LeftParen or TokenKind.Identifier or TokenKind.Cursor)
        )
        {
            var suggestion = isParameter
                ? $"'{Current.Text} == false' inside a condition that reads a member"
                : "'!( … )'";

            return Fail(bang, $"'!' applies to a boolean member or to '( … )'; write {suggestion}");
        }

        var operand = ParsePostfix();

        return operand is null
            ? null
            : new NotExpression(operand, TokenLocation.Of(filePath, bang));
    }

    // The calls and properties that follow a value: '.Contains(x)', '.Trim().Length', and '["k"] as Type'.
    private Expression? ParsePostfix()
    {
        var start = Position;
        var value = ParsePrimary();
        var chain = 0;

        while (value is not null && ContinuesPostfix(value))
        {
            var next = ParsePostfixLink(value, start);
            value = next is null ? null : Link(next, ref chain);
        }

        value = value is null ? null : ParseJsonCast(value, ref chain);

        if (value is null || !StartsInZone())
        {
            return value;
        }

        return inCheck
            ? Fail(
                Next,
                "'in zone' is not taken in a rule of the schema, as a check, a policy or an index; use it in a query or a mutation"
            )
            : ParseInZone(value, ref chain);
    }

    // 'instant in zone name' (093). 'zone' is also a good name for a list, so it is the word only before a value.
    private bool StartsInZone()
    {
        if (
            !IsWord("in")
            || StartsNewLineField()
            || Next is not { Kind: TokenKind.Identifier, Text: "zone" }
        )
        {
            return false;
        }

        var value = tokens[System.Math.Min(Position + 2, tokens.Count - 1)];
        var isList = parameterNames.Contains("zone");

        return value.Kind switch
        {
            TokenKind.String => true,
            TokenKind.Cursor => !isList,
            TokenKind.Identifier => (InDelimiters || !ItemEnd.IsNewLine(Next, value))
                && (
                    !(ClauseWords.Contains(value.Text) || ContinuesValue(value.Text))
                    || (parameterNames.Contains(value.Text) && !isList)
                ),
            _ => false,
        };
    }

    // The words that follow a whole value and open no clause.
    private static bool ContinuesValue(string word) =>
        word
            is "is"
                or "not"
                or "like"
                or "as"
                or "group"
                or "into"
                or "on"
                or "else"
                or "by"
                or "if"
                or "pick"
                or "for"
                or "lock"
                or "ascending"
                or "descending";

    private Expression? ParseInZone(Expression instant, ref int chain)
    {
        var location = Take();
        said?.Declare(Current, NameKind.InZone);
        Position++; // 'zone'

        if (Current.Kind == TokenKind.Cursor)
        {
            cursor?.Takes(new ExpectedTimeZone(cursor.CurrentScope));

            return Fail(Current, "expected the name of a time zone after 'in zone'");
        }

        var start = Current;

        if (ParsePrimary() is not { } zone)
        {
            return null;
        }

        return
            zone
                is NameExpression
                    or ParameterExpression
                    or SessionExpression
                    or LiteralExpression { Kind: LiteralKind.Text }
            ? Link(new InZoneExpression(instant, zone, location), ref chain)
            : Fail(
                start,
                "'in zone' takes the name of a time zone: a literal, a parameter, a member or a value of the session"
            );
    }

    private bool ContinuesPostfix(Expression value) =>
        Current.Kind == TokenKind.LeftBracket
        || (
            !inCheck
            && (
                IsCallOfPath(value)
                || (
                    Current.Kind is TokenKind.Dot or TokenKind.QuestionDot
                    && Next.Kind is TokenKind.Identifier or TokenKind.Cursor
                )
            )
        );

    // 'expr["key"]…["key"] as Type' (089): offers completion after ']' and after 'as', and reads the type name.
    private Expression? ParseJsonCast(Expression value, ref int chain)
    {
        if (!inCheck && value is ItemExpression item && Current.Kind == TokenKind.Cursor)
        {
            cursor?.Expects(new ExpectedJsonCast(cursor.CurrentScope, item));
        }

        if (!StartsJsonCast(value))
        {
            return value;
        }

        var asToken = Current;
        Position++; // 'as'

        if (Current.Kind == TokenKind.Cursor)
        {
            if (!inCheck)
            {
                cursor?.Takes(
                    value is ItemExpression
                        ? new ExpectedJsonValueType()
                        : new ExpectedCastType(cursor.CurrentScope, value)
                );
            }

            return Fail(Current, "expected a type after 'as'");
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            return Fail(Current, "expected a type after 'as'");
        }

        var firstType = Current;
        var (typeText, typeLocation, lastType) = ParseJsonCastTypeName();
        var wholeLocation = TokenLocation.Between(filePath, asToken, lastType);

        if (!inCheck && value is not ItemExpression)
        {
            said?.Declare(asToken, NameKind.ValueCast);
            said?.Describe(asToken, typeText);

            said?.Type(
                firstType with
                {
                    Text = typeText,
                    Length = lastType.Start + lastType.Length - firstType.Start,
                }
            );
        }
        else if (!inCheck)
        {
            said?.Declare(asToken, NameKind.JsonCast);

            if (JsonValueTypes.IsSupported(typeText))
            {
                said?.Describe(asToken, typeText);
                said?.Word(typeLocation, typeText, NameKind.ValueType);
            }
        }

        var (document, keys) = value is ItemExpression keyed
            ? keyed.UnwrapChain()
            : (value, new EquatableArray<Expression>([]));

        var cast = new JsonValueExpression(document, keys, typeText, typeLocation, wholeLocation)
        {
            Target = keys.Count == 0 ? CastTargetOf(typeText) : null,
        };

        return Link(cast, ref chain);
    }

    // The type that the name after 'as' means, through an alias of it; null for a name of none.
    private CastTarget? CastTargetOf(string written)
    {
        var meaning = TypeNames.Resolve(written);
        var name = meaning is AliasMeaning.OfType alias ? alias.Type : written;

        if (meaning is AliasMeaning.Broken || TypeNames.RefusedScalars.Contains(name))
        {
            OnBrokenType?.Invoke();
        }

        if (TypeNames.ScalarNamed(name) is { } scalar)
        {
            return new CastTarget(GoodbType.From(scalar.Base), scalar.Name, scalar.CSharp);
        }

        return TypeMap.TryMap(name, out _)
            ? new CastTarget(GoodbType.From(name), Scalar: null, CSharp: null)
            : null;
    }

    // Reads a bare type ('String') or module-qualified type ('billing.Money'); a member after a PascalCase type
    // ('as String.Length') stays unconsumed so the parser reports a syntax error instead of 'ORM671'.
    private (string Name, LocationInfo Location, Token LastToken) ParseJsonCastTypeName()
    {
        var first = Current;
        Position++;

        if (
            char.IsLower(first.Text[0])
            && Current.Kind == TokenKind.Dot
            && Next.Kind == TokenKind.Identifier
        )
        {
            Position++; // '.'
            var member = Current;
            Position++;

            return (
                first.Text + "." + member.Text,
                TokenLocation.Between(filePath, first, member),
                member
            );
        }

        return (first.Text, TokenLocation.Of(filePath, first), first);
    }

    private bool StartsJsonCast(Expression value)
    {
        if (!IsWord("as") || StartsNewLineField())
        {
            return false;
        }

        var afterType = tokens[System.Math.Min(Position + 2, tokens.Count - 1)];

        if (value is ItemExpression)
        {
            return Next.Kind == TokenKind.Cursor
                || (
                    Next.Kind == TokenKind.Identifier
                    && !ClauseWords.Contains(Next.Text)
                    && afterType.Kind is not (TokenKind.Equals or TokenKind.Colon)
                );
        }

        if (Next.Kind == TokenKind.Cursor)
        {
            return true;
        }

        if (
            Next.Kind != TokenKind.Identifier
            || afterType.Kind is TokenKind.Equals or TokenKind.Colon
        )
        {
            return false;
        }

        if (char.IsUpper(Next.Text[0]))
        {
            return true;
        }

        var qualified = tokens[System.Math.Min(Position + 3, tokens.Count - 1)];

        return afterType.Kind == TokenKind.Dot
            && qualified.Kind == TokenKind.Identifier
            && char.IsUpper(qualified.Text[0]);
    }

    // The '(' after 'a.title.Trim', whose last name is the method.
    private bool IsCallOfPath(Expression value) =>
        Current.Kind == TokenKind.LeftParen && value is NameExpression { Segments.Count: > 1 };

    // One call or property of 'value'.
    private Expression? ParsePostfixLink(Expression value, int receiverStart)
    {
        if (IsCallOfPath(value))
        {
            var path = (NameExpression)value;

            return ParseCall(Receiver(path), path.Segments[path.Segments.Count - 1], receiverStart);
        }

        if (Current.Kind == TokenKind.LeftBracket)
        {
            var open = Current;

            if (Next.Kind == TokenKind.Cursor)
            {
                _searched = new SearchedCollection(value, IsForKey: true, IsOfItem: true);
            }

            return ReadItemKey() is { } key
                ? new ItemExpression(
                    value,
                    key.Key,
                    TokenLocation.Between(filePath, open, key.Close)
                )
                : null;
        }

        var isConditional = Current.Kind == TokenKind.QuestionDot;
        Position++; // '.' or '?.'

        if (Current.Kind == TokenKind.Cursor)
        {
            return ExpectMember(value);
        }

        var member = new NameSegment(Current.Text, Take(), isConditional);

        if (Current.Kind == TokenKind.LeftParen)
        {
            return ParseCall(value, member, receiverStart);
        }

        // After an item, what follows is a member of an entity, which the schema knows.
        if (!StartsWithItem(value))
        {
            said?.Word(member.Location, member.Text, NameKind.BuiltinMember);
        }

        return new PropertyExpression(value, member.Text, member.Location)
        {
            IsConditional = isConditional,
            OldForm = member.Text == MethodCatalog.Length ? OldLength(receiverStart) : null,
        };
    }

    private static bool StartsWithItem(Expression value) =>
        value switch
        {
            ItemExpression => true,
            PropertyExpression x => StartsWithItem(x.Receiver),
            _ => false,
        };

    // The '[key]' of an item, which an assignment writes and a query reads: one reading for both.
    private (Expression Key, Token Close)? ReadItemKey()
    {
        Position++; // '['

        if (InsideDelimiters(() => Nested(ParseWhole)) is not { } key)
        {
            return null;
        }

        if (Current.Kind != TokenKind.RightBracket)
        {
            Fail(Current, "expected ']' after the key");

            return null;
        }

        var close = Current;
        Position++;

        return (key, close);
    }

    /// <summary>
    /// The key of the <c>[key]</c> that comes next, or <see langword="null"/> after reporting why it is none.
    /// </summary>
    public Expression? ParseItemKey()
    {
        var key = ReadItemKey()?.Key;

        return _hasRefusedQuery ? null : key;
    }

    // What a method is called on: the path before its name.
    private static NameExpression Receiver(NameExpression path) =>
        path with
        {
            Segments = new EquatableArray<NameSegment>([
                .. path.Segments.Take(path.Segments.Count - 1),
            ]),
        };

    private Expression? ParseCall(Expression receiver, NameSegment method, int receiverStart)
    {
        if (AggregateFunctions.FromRemovedMethod(method.Text) is { } removedKind)
        {
            ReportRemovedAggregateMethod(receiver, receiverStart, method, removedKind);

            return null;
        }

        said?.Word(method.Location, method.Text, NameKind.Method);
        Position++; // '('

        if (Current.Kind == TokenKind.Cursor)
        {
            cursor?.Takes(new ExpectedWords([]));
        }

        var open = Position - 1;

        if (ParseArguments() is not { } arguments)
        {
            return null;
        }

        if (LanguageFunctions.InPlaceOf(method.Text) is { } function)
        {
            return InPlaceOf(receiver, function, arguments, receiverStart, open);
        }

        return new CallExpression(
            receiver,
            method.Text,
            new EquatableArray<Expression>([.. arguments]),
            method.Location
        )
        {
            IsConditional = method.IsConditional,
            OldForm =
                method.Text == MethodCatalog.Contains && arguments.Count == 1
                    ? OldContains(arguments[0], receiverStart, open)
                    : null,
        };
    }

    // The call of the function that took the place of a method (105), after saying what is written instead.
    private FunctionExpression InPlaceOf(
        Expression receiver,
        LanguageFunction function,
        List<Expression> arguments,
        int start,
        int open
    )
    {
        var isHidden = TypeNames.Functions.Contains(function.Name);
        var given = arguments.Count == 0 ? string.Empty : ", " + NewText(open + 1, Position - 1);
        var text = $"{NameOf(function)}({NewText(start, open - 2)}{given})";
        var location = TokenLocation.Between(filePath, tokens[start], tokens[Position - 1]);

        Tell(new OldForm(location, WrittenText(start, Position), text), start);

        return new FunctionExpression(
            LanguageFunctions.Library,
            function.Name,
            new EquatableArray<Expression>([receiver, .. arguments]),
            location
        )
        {
            IsNamedAlone = !isHidden,
        };
    }

    // '.Contains(x)', which is 'contains(text, x)' or 'x in collection': the type of what it is of says which.
    private OldForm OldContains(Expression sought, int start, int open)
    {
        var written = WrittenText(start, Position);
        var receiver = NewText(start, open - 2);
        var given = NewText(open + 1, Position - 1);
        var location = TokenLocation.Between(filePath, tokens[start], tokens[Position - 1]);
        var element = IsLooserThanIn(sought) ? $"({given})" : given;
        var isNegated = start > 0 && tokens[start - 1].Kind == TokenKind.Bang;

        return new OldForm(
            location,
            written,
            $"{NameOf(LanguageFunctions.Find("contains")!)}({receiver}, {given})"
        )
        {
            OfCollection = isNegated
                ? new OldForm(
                    TokenLocation.Between(filePath, tokens[start - 1], tokens[Position - 1]),
                    "!" + written,
                    $"{element} not in {receiver}"
                )
                : new OldForm(location, written, $"{element} in {receiver}"),
        };
    }

    // '.Length', which a member of an entity may be called too: the schema says which it is.
    private OldForm OldLength(int start)
    {
        var form = new OldForm(
            TokenLocation.Between(filePath, tokens[start], tokens[Position - 1]),
            WrittenText(start, Position),
            $"{NameOf(LanguageFunctions.Length)}({NewText(start, Position - 2)})"
        );

        _newTexts.Add((start, Position, form.Text));

        return form;
    }

    private void Tell(OldForm form, int start)
    {
        _newTexts.Add((start, Position, form.Text));
        diagnostics.Add(form.Problem());
        OnRemovedForm?.Invoke();
    }

    private string NameOf(LanguageFunction function) =>
        IsOfAMigration || TypeNames.Functions.Contains(function.Name)
            ? function.Qualified
            : function.Name;

    // What binds less than 'in' does is written in parentheses before it.
    private static bool IsLooserThanIn(Expression expression) =>
        expression
            is LogicalExpression
                or ComparisonExpression
                or ChoiceExpression
                or CoalesceExpression
                or NullTestExpression
                or LikeExpression
                or MembershipExpression
                or NotExpression;

    private string WrittenText(int start, int end) =>
        RemovedAggregateSuggestion.JoinTokens(tokens, start, end);

    // The tokens with what each removed form among them is written as now.
    private string NewText(int start, int end)
    {
        var text = new List<Token>();
        var i = start;

        while (i < end)
        {
            var form = _newTexts
                .Where(x => x.Start == i && x.End <= end)
                .OrderByDescending(x => x.End)
                .FirstOrDefault();

            if (form.Text is null)
            {
                text.Add(tokens[i]);
                i++;

                continue;
            }

            text.Add(tokens[i] with { Kind = TokenKind.Identifier, Text = form.Text });
            i = form.End;
        }

        return RemovedAggregateSuggestion.JoinTokens(text, 0, text.Count);
    }

    // 087 FR-015: PascalCase aggregate methods (.Count, .Any, .All, .Sum, .Average, .Min, .Max) were removed.
    private void ReportRemovedAggregateMethod(
        Expression receiver,
        int receiverStart,
        NameSegment method,
        AggregateKind kind
    )
    {
        var openParen = Position;
        var receiverEnd = System.Math.Max(receiverStart, openParen - 2);
        var closeParen = FindClosingParen(openParen);

        if (closeParen >= 0)
        {
            Position = closeParen + 1;
        }
        else
        {
            Position = openParen + 1;
        }

        // The function that is advised would take the query that was just refused.
        if (receiver.DescendantsAndSelf().Any(x => x is RefusedQueryExpression))
        {
            return;
        }

        var (removed, replacement) = RemovedAggregateSuggestion.For(
            tokens,
            receiverStart,
            receiverEnd,
            kind,
            method.Text,
            openParen,
            closeParen >= 0 ? closeParen : openParen
        );

        var location =
            closeParen >= 0
                ? TokenLocation.Between(filePath, tokens[receiverStart], tokens[closeParen])
                : method.Location;

        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                location,
                new EquatableArray<string>([removed, replacement])
            )
        );
    }

    private int FindClosingParen(int openParen)
    {
        var depth = 0;

        for (var i = openParen; i < tokens.Count && tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            if (tokens[i].Kind == TokenKind.LeftParen)
            {
                depth++;
            }
            else if (tokens[i].Kind == TokenKind.RightParen)
            {
                depth--;

                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private bool StartsLambda() =>
        Current.Kind == TokenKind.Identifier && Next.Kind == TokenKind.FatArrow;

    private Expression? ParseLambda()
    {
        var name = Current;
        var location = TokenLocation.Between(filePath, name, Next);
        Position += 2; // name '=>'

        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                location,
                new EquatableArray<string>([
                    $"'{name.Text} => …'",
                    $"an aggregate function with a query, as in 'any(from {name.Text} in … where …)'",
                ])
            )
        );

        return null;
    }

    private Expression? ParsePrimary()
    {
        var token = Current;

        switch (token.Kind)
        {
            case TokenKind.LeftParen:
                return ParseGroup();
            case TokenKind.Parameter:
                said?.Use(token, names);

                return new ParameterExpression(token.Text, Take());
            case TokenKind.String:
                return new LiteralExpression(LiteralKind.Text, decodeText(token.Text), Take());
            case TokenKind.Number
            or TokenKind.MalformedNumber
            or TokenKind.ExponentNumber when IsNumberHere(token):
                return new LiteralExpression(LiteralKind.Number, token.Text, Take());
            case TokenKind.Minus when IsNumberHere(Next):
                var number = Next;
                Position += 2;

                return new LiteralExpression(
                    LiteralKind.Number,
                    "-" + number.Text,
                    TokenLocation.Between(filePath, token, number)
                );
            case TokenKind.Identifier:
                return ParseWordOrName();
            case TokenKind.Cursor:
                return ExpectValue();
            case TokenKind.Dot:
                return Removed(
                    "leading-dot members ('.field') were removed; use alias-qualified members like 'u.field'"
                );
            case TokenKind.LeftBracket when Position == _start && RefusalOfList() is { } refusal:
                return Fail(token, refusal);
            default:
                return Fail(
                    token,
                    $"expected a member, a parameter or a literal but found '{Describe(token)}'"
                );
        }
    }

    // What is said of a list that a whole collection is assigned, or null where none is.
    private string? RefusalOfList() =>
        AssignedTo is not { WholeBy: { } assignment } member ? null
        : IsOfAMigration ? ListInText.RefusalInAMigration(tokens, Position, member, assignment)
        : ListInText.RefusalInAUnit(tokens, Position, member, assignment, IsTakenForParameter);

    private Expression? ParseGroup()
    {
        var open = Current;
        Position++;

        if (StartsQuery())
        {
            return Nested(() => ParseQueryInParentheses(open));
        }

        var inner = InsideDelimiters(() => Nested(ParseWhole));

        if (inner is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.RightParen)
        {
            if (inCheck && Current.Kind == TokenKind.Cursor)
            {
                cursor?.Takes(new ExpectedWords([]));
            }

            return Fail(Current, $"expected ')' but found '{Describe(Current)}'");
        }

        var close = Current;
        Position++;

        return new GroupedExpression(inner, TokenLocation.Between(filePath, open, close));
    }

    // 'from x in' can only open a query: two names in a row are no expression.
    // A parameter may be called 'from', so '(from in list)' and '(from not in list)' compare it.
    private bool StartsQuery() => !inCheck && (StartsFrom() || StartsLetOfQuery());

    // A 'let' before the 'from' (107): no expression has two names in a row and a '=' after them.
    private bool StartsLetOfQuery() =>
        IsWord("let")
        && Next.Kind == TokenKind.Identifier
        && Position + 2 < tokens.Count
        && tokens[Position + 2].Kind == TokenKind.Equals;

    private bool StartsFrom() =>
        IsWord("from")
        && Next is { Kind: TokenKind.Identifier, Text: not ("in" or "not") }
        && (
            Position + 2 < tokens.Count
                && tokens[Position + 2] is { Kind: TokenKind.Identifier, Text: "in" }
            || StartsRefusedQuery()
        );

    // Where no query may be, 'from x' is refused as one before its 'in' is written, unless 'from' is a parameter.
    private bool StartsRefusedQuery() =>
        parseSubquery is null
        && !parameterNames.Contains("from")
        && Next.Text is not ("is" or "like" or "as" or "and" or "or");

    private Expression? ParseQueryInParentheses(Token open)
    {
        if (parseSubquery is null)
        {
            Report(
                NestedQueryRefusal?.Descriptor ?? DiagnosticDescriptors.UnsupportedForm,
                Current,
                NestedQueryRefusal?.SubqueryMessage
                    ?? "a query in parentheses is only written in a 'query'"
            );

            return PassOverQuery(open);
        }

        var (query, position) = parseSubquery(Position, _nesting, SubqueryRole.Parenthesized);
        Position = position;

        if (query is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.RightParen)
        {
            return Fail(Current, $"expected ')' but found '{Describe(Current)}'");
        }

        var close = Current;
        Position++;

        return new SubqueryExpression(query, TokenLocation.Between(filePath, open, close));
    }

    // Goes on after the ')' of a query that was refused, so that what is left of it is not read as something else (242).
    // Without its ')', the query takes all that is left of the block around it.
    private RefusedQueryExpression? PassOverQuery(Token open)
    {
        _hasRefusedQuery = true;
        var (parentheses, braces) = (1, 0);

        for (; Current.Kind != TokenKind.EndOfFile; Position++)
        {
            switch (Current.Kind)
            {
                case TokenKind.LeftParen:
                    parentheses++;
                    break;
                case TokenKind.RightParen when parentheses > 1:
                    parentheses--;
                    break;
                case TokenKind.RightParen:
                    var close = Current;
                    Position++;

                    return new RefusedQueryExpression(TokenLocation.Between(filePath, open, close));
                case TokenKind.LeftBrace:
                    braces++;
                    break;
                case TokenKind.RightBrace when braces > 0:
                    braces--;
                    break;
                case TokenKind.RightBrace:
                    return null;
            }
        }

        return null;
    }

    // 087: 'count(…)', 'any(…)', 'all(…)', 'sum(…)', 'average(…)', 'min(…)', 'max(…)'.
    private Expression? ParseAggregateCall(Token nameToken, AggregateKind kind)
    {
        said?.Word(nameToken, NameKind.AggregateFunction);
        Position++; // aggregate name
        var open = Current;
        Position++; // '('

        if (Current.Kind == TokenKind.Cursor)
        {
            cursor?.Takes(
                new ExpectedAggregateArgument(
                    cursor.CurrentScope,
                    kind,
                    QueryReaderOf(kind) is not null
                )
                {
                    IsQueryAlone = parseSubquery is null,
                }
            );

            return Fail(Current, $"expected a collection or a query in '{nameToken.Text}(…)'");
        }

        if (Current.Kind == TokenKind.RightParen)
        {
            return ParseEmptyAggregate(nameToken, kind);
        }

        if (StartsDistinctInAggregate())
        {
            RefuseDistinctInAggregate(kind);

            // A check has no query to pass over.
            return inCheck || parseSubquery is not null ? null : PassOverQuery(open);
        }

        if (StartsQuery())
        {
            return ParseAggregateSubquery(nameToken, kind, open);
        }

        return ParseAggregateExpression(nameToken, kind);
    }

    private Expression? ParseEmptyAggregate(Token nameToken, AggregateKind kind)
    {
        var emptyClose = Current;
        Position++;

        var expected =
            AggregateFunctions.ShapeOf(kind).AcceptsBareCollection
                ? $"'{nameToken.Text}' takes a collection or a query, as in '{nameToken.Text}(c.orders)'"
            : kind == AggregateKind.All
                ? "'all' takes a query that selects a Bool condition, as in 'all(from x in … select …)'"
            : $"'{nameToken.Text}' takes a query that selects one value, as in '{nameToken.Text}(from x in … select …)'";

        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidAggregateArgument,
                TokenLocation.Between(filePath, nameToken, emptyClose),
                new EquatableArray<string>([expected])
            )
        );

        return null;
    }

    private bool StartsDistinctInAggregate() =>
        IsWord("distinct")
        && Next.Kind
            is not (
                TokenKind.RightParen
                or TokenKind.Dot
                or TokenKind.QuestionDot
                or TokenKind.LeftParen
            );

    private void RefuseDistinctInAggregate(AggregateKind kind)
    {
        var message =
            kind == AggregateKind.Count
                ? "there is no 'count(distinct …)'; write 'count(from x in … select distinct …)'"
                : "'distinct' cannot be written here; write 'count(from x in … select distinct …)'";

        Report(DiagnosticDescriptors.InvalidAggregateArgument, Current, message);
    }

    private Expression? ParseAggregateSubquery(Token nameToken, AggregateKind kind, Token open)
    {
        if (QueryReaderOf(kind) is not { } parse)
        {
            RefuseAggregateQuery(nameToken);

            return PassOverQuery(open);
        }

        return Nested(() => ParseAggregateQuery(nameToken, kind, open, parse));
    }

    // What reads a query written directly inside the function, or null where it takes none.
    private SubqueryParser? QueryReaderOf(AggregateKind kind) =>
        parseSubquery ?? (AggregatesOfWrite.Contains(kind) ? ParseQueryOfWrite : null);

    private void RefuseAggregateQuery(Token nameToken)
    {
        if (NestedQueryRefusal is { } refusal)
        {
            Report(refusal.Descriptor, nameToken, refusal.AggregateMessage);

            return;
        }

        Report(
            DiagnosticDescriptors.AggregateNotAllowedHere,
            nameToken,
            nameToken.Text,
            AggregateRefusalPlace ?? checkedBy,
            AggregateRefusalReason
        );
    }

    private Expression? ParseAggregateExpression(Token nameToken, AggregateKind kind)
    {
        var start = Position;
        var outer = _aggregate;
        _aggregate = (kind, start);
        var argument = InsideDelimiters(() => Nested(ParseOtherChoice));
        _aggregate = outer;

        if (argument is null)
        {
            return null;
        }

        if (Current.Kind == TokenKind.Comma)
        {
            return Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                Current,
                $"'{nameToken.Text}' takes one argument: a collection or a query"
            );
        }

        if (Current.Kind != TokenKind.RightParen)
        {
            return Fail(Current, $"expected ')' but found '{Describe(Current)}'");
        }

        var close = Current;
        Position++;

        if (argument.Unwrapped is SubqueryExpression { IsOfAggregate: false })
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidAggregateArgument,
                    argument.Location,
                    new EquatableArray<string>([
                        $"write the query directly inside '{nameToken.Text}(…)' without extra parentheses",
                    ])
                )
            );

            return null;
        }

        var location = TokenLocation.Between(filePath, nameToken, close);
        var text = TextWithEach(start, Position - 1);

        if (
            text is not null
            && AggregateFunctions.ShapeOf(kind).AcceptsEach
            && argument.Unwrapped is NameExpression path
            && EachForm.QueryOf(path, names, parameterNames) is { } query
        )
        {
            SayEach(query.Query);

            return ParsedEach(nameToken, new EachArgument(text, path), query, kind, location);
        }

        return new AggregateCallExpression(kind, argument, location)
        {
            Each = text is null ? null : new EachArgument(text, Path: null),
        };
    }

    // 087: 'sum(c.orders.each.total)', which is refused where its query is.
    private Expression? ParsedEach(
        Token nameToken,
        EachArgument each,
        SubqueryExpression query,
        AggregateKind kind,
        LocationInfo location
    )
    {
        if (parseSubquery is null)
        {
            RefuseAggregateQuery(nameToken);
            _hasRefusedQuery = true;

            return new RefusedQueryExpression(location);
        }

        var root = query.Query.SourceSegments[0];
        said?.Use(root.Text, root.Location, names);

        return new AggregateCallExpression(kind, query, location) { Each = each };
    }

    // 'each' declares the row that it stands for, and what declares it begins with the collection.
    private void SayEach(QueryBlockModel query)
    {
        var start = query.SourceSegments[0].Location.TextSpan.Start;

        said?.Index.Covers(
            query.Location,
            new TextSpan(start, query.Location.TextSpan.End - start)
        );
    }

    private string? TextWithEach(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (tokens[i] is { Kind: TokenKind.Identifier, Text: EachForm.Word })
            {
                return RemovedAggregateSuggestion.JoinTokens(tokens, start, end);
            }
        }

        return null;
    }

    private Expression? ParseAggregateQuery(
        Token nameToken,
        AggregateKind kind,
        Token open,
        SubqueryParser parse
    )
    {
        var (query, position) = parse(
            Position,
            _nesting,
            kind == AggregateKind.Any ? SubqueryRole.Test : SubqueryRole.Aggregate
        );

        Position = position;

        if (query is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.RightParen)
        {
            return Fail(Current, $"expected ')' but found '{Describe(Current)}'");
        }

        var close = Current;
        Position++;

        var subquery = new SubqueryExpression(query, TokenLocation.Between(filePath, open, close))
        {
            IsOfAggregate = true,
        };

        return new AggregateCallExpression(
            kind,
            subquery,
            TokenLocation.Between(filePath, nameToken, close)
        );
    }

    // 'now()', which has no argument, or 'module::name(arguments)'.
    private Expression? ParseFunction()
    {
        var library = Current;
        Position += 2; // the library and '::'

        if (Current.Kind == TokenKind.Cursor)
        {
            cursor?.Takes(
                library.Text == LanguageFunctions.Library
                    ? new ExpectedWords([])
                    : new ExpectedFunction(library.Text)
            );
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            return Fail(Current, "expected a function name after '::'");
        }

        if (library.Text != LanguageFunctions.Library)
        {
            // A function of a module takes the point, as its entities do (049).
            if (qualifications?.IsModule(library.Text) is true)
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.RemovedDeclarationSyntax,
                        TokenLocation.Between(filePath, library, Current),
                        new EquatableArray<string>([
                            $"'{library.Text}::{Current.Text}'",
                            $"'{library.Text}.{Current.Text}'",
                        ])
                    )
                );
            }

            return ParseDatabaseCall(library, library);
        }

        var name = Current.Text;

        said?.Word(
            TokenLocation.Between(filePath, library, Current),
            library.Text + "::" + name,
            NameKind.Function
        );

        Position++;

        if (Current.Kind != TokenKind.LeftParen)
        {
            return Fail(Current, "expected '(' after the native function name");
        }

        Position++;

        if (Current.Kind != TokenKind.RightParen)
        {
            if (Current.Kind == TokenKind.Cursor)
            {
                cursor?.Takes(new ExpectedWords([]));
            }

            return Fail(Current, "expected ')' to close the native function call");
        }

        var close = Current;
        Position++;

        var location = TokenLocation.Between(filePath, library, close);
        var isHidden = TypeNames.Functions.Contains(name);

        // A function that there is not has no new form, and what a check refuses is said by who refuses it.
        if (!inCheck && LanguageFunctions.Find(name) is { } function)
        {
            Tell(
                new OldForm(location, $"{library.Text}::{name}()", NameOf(function) + "()"),
                Position - 5
            );
        }

        return new FunctionExpression(
            library.Text,
            name,
            new EquatableArray<Expression>([]),
            location
        )
        {
            IsNamedAlone = !isHidden && LanguageFunctions.Find(name) is not null,
        };
    }

    // 'name(arguments)' from its name on; 'first' is where the call starts.
    private Expression? ParseDatabaseCall(Token? library, Token first)
    {
        var name = Current;
        Position++;

        if (Current.Kind != TokenKind.LeftParen)
        {
            return Fail(Current, "expected '(' after the function name");
        }

        said?.Function(library, name);
        Position++;

        if (ParseArguments() is not { } arguments)
        {
            return null;
        }

        var close = tokens[Position - 1];

        return new FunctionExpression(
            library?.Text,
            name.Text,
            new EquatableArray<Expression>([.. arguments]),
            TokenLocation.Between(filePath, first, close)
        );
    }

    // What stands between '(' and ')', past the latter; null after reporting why it cannot be read.
    private List<Expression>? ParseArguments(LanguageFunction? function = null)
    {
        var arguments = InsideDelimiters(() => ReadArguments(function));

        if (arguments is null)
        {
            return null;
        }

        Position++;

        return arguments;
    }

    private List<Expression>? ReadArguments(LanguageFunction? function)
    {
        var arguments = new List<Expression>();

        while (Current.Kind != TokenKind.RightParen)
        {
            if (function is not null && (Current.Kind == TokenKind.Cursor || AsksFunctionOfCheck()))
            {
                AskArgument(function, arguments);
            }

            var argument = StartsLambda() ? Nested(ParseLambda) : Nested(ParseOtherChoice);

            if (argument is null)
            {
                return null;
            }

            arguments.Add(argument);

            if (Current.Kind == TokenKind.Comma)
            {
                Position++;
            }
            else if (Current.Kind != TokenKind.RightParen)
            {
                Fail(Current, $"expected ')' but found '{Describe(Current)}'");

                return null;
            }
        }

        return arguments;
    }

    // The key of a map is of the type of its keys, and every other argument of the type that the function says.
    private void AskArgument(LanguageFunction function, List<Expression> before)
    {
        if (before.Count >= function.Parameters.Count)
        {
            cursor?.Takes(new ExpectedWords([]));
        }
        else if (function == LanguageFunctions.HasKey && before.Count == 1)
        {
            _searched = new SearchedCollection(before[0], IsForKey: true);
        }
        else
        {
            _argumentType = function.Parameters[before.Count].Type;
        }
    }

    private List<LiteralExpression>? ReadListItems()
    {
        var items = new List<LiteralExpression>();

        while (Current.Kind != TokenKind.RightBracket)
        {
            // Only for a cursor in this list: a build reads the item, and says what is wrong with it.
            if (StartsNoLiteral() && CursorInBracketList(Position))
            {
                cursor?.Takes(new ExpectedWords([]));

                Fail(
                    Current,
                    "a list in brackets holds literals; pass other values as a list parameter"
                );

                return null;
            }

            // Only for a completion: the next item is left unread, for what reads the body to find its cursor.
            if (cursor is not null && StartsNextItem(Position, inParentheses: false))
            {
                Fail(Current, $"expected a value or ']', but found '{Describe(Current)}'");

                return null;
            }

            var start = Current;
            var startAt = Position;

            switch (ParsePrimary())
            {
                case null:
                    return null;
                case LiteralExpression literal:
                    items.Add(literal);
                    break;
                default:
                    if (CursorInBracketList(startAt))
                    {
                        cursor?.Takes(new ExpectedWords([]));
                    }

                    Fail(
                        start,
                        "a list in brackets holds literals; pass other values as a list parameter"
                    );

                    return null;
            }

            if (Current.Kind == TokenKind.Comma && Next.Kind != TokenKind.RightBracket)
            {
                Position++;
            }
            else if (Current.Kind != TokenKind.RightBracket)
            {
                if (CursorInBracketList(Position))
                {
                    cursor?.Takes(new ExpectedWords([]));
                }

                Fail(Current, $"expected ',' and a value, or ']', but found '{Describe(Current)}'");

                return null;
            }
        }

        return items;
    }

    // 'now()', 'std.now()' and the 'std::now()' that was, and any other function of the language, where a rule of the schema
    // is read (105).
    private bool StartsLanguageCallOfCheck()
    {
        var name =
            Next.Kind == TokenKind.LeftParen ? Current
            : Current.Text == LanguageFunctions.Library
            && Next.Kind is TokenKind.Dot or TokenKind.DoubleColon
            && NamesCall()
                ? tokens[Position + 2]
            : default(Token?);

        return name is { } called && LanguageFunctions.Find(called.Text) is not null;
    }

    // The clock is said by who asked for the condition why it is not read; the others are refused here.
    private Expression? ParseLanguageCallOfCheck()
    {
        var first = Current;
        var isAlone = Next.Kind == TokenKind.LeftParen;
        var name = isAlone ? first : tokens[Position + 2];

        if (LanguageFunctions.Find(name.Text) is { FollowsRulesOfZones: true })
        {
            return Fail(first, ReasonsOfNoCall.RulesOfZonesChange(name.Text));
        }

        if (TakesFunctionsInCheck && LanguageFunctions.Find(name.Text) is { IsTakenInCheck: true })
        {
            return ParseFunctionOfCheck(first, isAlone);
        }

        if (!readsNow || name.Text != LanguageFunctions.Now.Name)
        {
            return Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                first,
                isAlone ? name.Text : $"{LanguageFunctions.Library}.{name.Text}",
                checkedBy,
                TakesFunctionsInCheck
                    ? ReasonsOfNoCall.NotTakenInCheck
                    : ReasonsOfNoCall.ReadsMembersAsTheyAre
            );
        }

        if (!isAlone)
        {
            Position += 2; // 'std' and '.'
        }

        return ParseLanguageCall(first);
    }

    // One of a text (124), unless the module has a function of its own by the name.
    private Expression? ParseFunctionOfCheck(Token first, bool isAlone)
    {
        if (isAlone && DeclaresFunction?.Invoke(first.Text) == true)
        {
            return Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                first,
                first.Text,
                checkedBy,
                ReasonsOfNoCall.HidesOneOfCheck(first.Text)
            );
        }

        var start = Position;
        var usesColons = Next.Kind == TokenKind.DoubleColon;

        if (!isAlone)
        {
            Position += 2; // 'std' and '.', or the '::' that was
        }

        var call = ParseLanguageCall(first);

        if (usesColons && call is not null)
        {
            TellRemovedPrefix(call, start);
        }

        return isAlone && DeclaresFunction is null && call is not null
            ? call with
            {
                Library = null,
                IsNamedAlone = false,
            }
            : call;
    }

    // 'std::name(…)' of a check, from the token at 'start' to the one before this: what it computes is read on.
    private void TellRemovedPrefix(FunctionExpression call, int start)
    {
        var arguments = NewText(start + 4, Position - 1); // past 'std', '::', the name and '('
        var removed = WrittenText(start, Position);

        Tell(new OldForm(call.Location, removed, $"{call.Written}({arguments})"), start);
    }

    // A check writes no call of a function of the database.
    private Expression? RefuseCall() =>
        Report(
            DiagnosticDescriptors.FunctionNotCalledHere,
            Current,
            Current.Text,
            checkedBy,
            ReasonOfDatabaseCall
        );

    // Without the parenthesis it is no call, as in the 'a::int' of PostgreSQL.
    private bool NamesCall() =>
        tokens[System.Math.Min(Position + 2, tokens.Count - 1)].Kind == TokenKind.Identifier
        && tokens[System.Math.Min(Position + 3, tokens.Count - 1)].Kind == TokenKind.LeftParen;

    private bool NamesUnknownFunction() =>
        NamesCall()
        && (
            Current.Text != LanguageFunctions.Library
            || LanguageFunctions.Find(tokens[System.Math.Min(Position + 2, tokens.Count - 1)].Text)
                is null
        );

    // A check writes no call, so a function that there is not is refused where it is read.
    private Expression? RefuseFunction()
    {
        if (Next.Kind == TokenKind.DoubleColon && Current.Text != LanguageFunctions.Library)
        {
            var name = tokens[System.Math.Min(Position + 2, tokens.Count - 1)];

            return Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                Current,
                Current.Text + "::" + name.Text,
                checkedBy,
                ReasonOfDatabaseCall
            );
        }

        if (ParseFunction() is FunctionExpression call)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.InvalidOperand,
                    call.Location,
                    new EquatableArray<string>([LanguageFunctions.Unknown(call.Name)])
                )
            );
        }

        return null;
    }

    // A unit reads the values of the session, and of the conditions that of a policy does (041).
    private bool ReadsSession => inCheck ? conditionReadsSession : HasSession;

    private bool AsksSessionValue() => IsWord(SessionExpression.Library) && AsksAfterPoint();

    // After 'std.' in a check (124).
    private bool AsksFunctionOfCheck() =>
        TakesFunctionsInCheck && IsWord(LanguageFunctions.Library) && AsksAfterPoint();

    private bool AsksAfterPoint() => IsAt(1, TokenKind.Dot) && IsAt(2, TokenKind.Cursor);

    private bool IsAt(int offset, TokenKind kind) =>
        Position + offset < tokens.Count && tokens[Position + offset].Kind == kind;

    // 'module.session.' (123), with the name of the value or where it is asked for. In a unit the module is no name of the
    // unit, as in the call of a function; in a condition of the schema no path has three names.
    private bool StartsSessionOfModule(TokenKind last) =>
        Current.Kind == TokenKind.Identifier
        && IsAt(1, TokenKind.Dot)
        && IsAt(2, TokenKind.Identifier)
        && tokens[Position + 2].Text == SessionExpression.Library
        && IsAt(3, TokenKind.Dot)
        && IsAt(4, last)
        && !IsAt(5, TokenKind.LeftParen)
        && (inCheck || !IsNameOfTheUnit(Current.Text));

    // Also a row that a group took out of sight, for what is said of that.
    private bool IsNameOfTheUnit(string name) =>
        names?.Find(name) is not null
        || names?.WasBeforeGroup(name) is true
        || parameterNames.Contains(name)
        || IsNameAround(name);

    private SessionExpression ParseSessionOfModule()
    {
        var module = Current;
        var name = tokens[Position + 4];
        Position += 5;

        if (qualifications?.IsModule(module.Text) is true)
        {
            qualifications.Qualifies(module.Text);
        }

        said?.SessionValue(module, name);

        return new SessionExpression(
            SessionName.InModule(module.Text, name.Text),
            TokenLocation.Between(filePath, module, name)
        );
    }

    private Expression? AskSessionValue(string? module)
    {
        cursor?.Takes(
            ReadsSession
                ? new ExpectedSessionValue(IsAfterPrefix: true) { Module = module }
                : new ExpectedWords([])
        );

        return Fail(Current, "expected the name of a session value");
    }

    // Without a '(' it is a value of the session, and no call.
    private bool StartsSessionValue() =>
        IsWord(SessionExpression.Library)
        && Next.Kind is TokenKind.Dot or TokenKind.DoubleColon
        && Position + 2 < tokens.Count
        && tokens[Position + 2].Kind == TokenKind.Identifier
        && (Position + 3 >= tokens.Count || tokens[Position + 3].Kind != TokenKind.LeftParen);

    // A function that the module declares is called by its name, and that of the language after 'std.' (105).
    private bool IsFunctionOfLanguage(string name) =>
        LanguageFunctions.Find(name) is not null && !TypeNames.Functions.Contains(name);

    private bool NamesFunctionOfLibrary(Token first) =>
        !inCheck
        && first.Text == LanguageFunctions.Library
        && Next.Kind == TokenKind.Dot
        && tokens[System.Math.Min(Position + 2, tokens.Count - 1)].Kind == TokenKind.Identifier
        && tokens[System.Math.Min(Position + 3, tokens.Count - 1)].Kind == TokenKind.LeftParen;

    // 'name(arguments)' of a function of the language, from its name on; 'first' is where the call starts.
    private FunctionExpression? ParseLanguageCall(Token first)
    {
        var name = Current;
        Position += 2; // the name and '('

        said?.Word(TokenLocation.Of(filePath, name), name.Text, NameKind.Function);

        if (ParseArguments(LanguageFunctions.Find(name.Text)) is not { } arguments)
        {
            return null;
        }

        return new FunctionExpression(
            LanguageFunctions.Library,
            name.Text,
            new EquatableArray<Expression>([.. arguments]),
            TokenLocation.Between(filePath, first, tokens[Position - 1])
        )
        {
            IsNamedAlone = first == name,
        };
    }

    // 'module.name(' where the module is no name of the unit: a method follows a row or a 'let'.
    private bool NamesFunctionOfModule(Token first) =>
        !inCheck
        && Next.Kind == TokenKind.Dot
        && (TakesUnknownModules || qualifications?.IsModule(first.Text) is true)
        && names?.Find(first.Text) is null
        && !parameterNames.Contains(first.Text)
        && tokens[System.Math.Min(Position + 2, tokens.Count - 1)].Kind == TokenKind.Identifier
        && tokens[System.Math.Min(Position + 3, tokens.Count - 1)].Kind == TokenKind.LeftParen;

    private Expression? ParseWordOrName()
    {
        var first = Current;

        if (AsksSessionValue())
        {
            Position += 2; // 'session' and '.'

            return AskSessionValue(module: null);
        }

        if (StartsSessionOfModule(TokenKind.Cursor))
        {
            Position += 4; // the module, 'session' and two '.'

            return AskSessionValue(first.Text);
        }

        if (StartsSessionOfModule(TokenKind.Identifier))
        {
            return ParseSessionOfModule();
        }

        if (StartsSessionValue())
        {
            var library = Current;
            var usesColons = Next.Kind == TokenKind.DoubleColon;
            Position += 2; // 'session' and '.'
            var name = Current;
            Position++;

            var location = TokenLocation.Between(filePath, library, name);
            said?.SessionValue(name);

            if (usesColons)
            {
                Tell(
                    new OldForm(
                        location,
                        $"{library.Text}::{name.Text}",
                        SessionExpression.Prefix + name.Text
                    ),
                    Position - 3
                );
            }

            return new SessionExpression(SessionName.Own(name.Text), location);
        }

        if (AsksFunctionOfCheck())
        {
            var addedTo = AddedHere();
            Position += 2; // 'std' and '.'

            cursor?.Takes(
                new ExpectedCheckFunction(IsAfterPrefix: true)
                {
                    ArgumentType = _argumentType,
                    AddedTo = addedTo,
                }
            );

            return Fail(Current, "expected the name of a function of the language after 'std.'");
        }

        if (inCheck && StartsLanguageCallOfCheck())
        {
            return ParseLanguageCallOfCheck();
        }

        if (Next.Kind == TokenKind.DoubleColon)
        {
            if (!inCheck || (readsNow && NamesCall() && !NamesUnknownFunction()))
            {
                return ParseFunction();
            }

            if (NamesUnknownFunction())
            {
                return RefuseFunction();
            }
        }

        if (!inCheck && first.Text == LanguageFunctions.Library && AsksAfterPoint())
        {
            Position += 2; // 'std' and '.'
            cursor?.Takes(new ExpectedFunction(LanguageFunctions.Library));

            return Fail(Current, "expected the name of a function of the language after 'std.'");
        }

        if (NamesFunctionOfLibrary(first))
        {
            Position += 2; // 'std' and '.'

            return ParseLanguageCall(first);
        }

        if (NamesFunctionOfModule(first))
        {
            qualifications?.Qualifies(first.Text);
            Position += 2; // the module and '.'

            return ParseDatabaseCall(library: first, first);
        }

        if (Next.Kind is not (TokenKind.Dot or TokenKind.QuestionDot))
        {
            switch (first.Text)
            {
                case "true" or "false":
                    return new LiteralExpression(LiteralKind.Boolean, first.Text, Take());
                case "null":
                    return Fail(
                        first,
                        NullExpression.Misplaced
                            + "; to ask whether a value is missing, write 'is null' or 'is not null'"
                    );
                case "not" when Next.Kind is TokenKind.Identifier or TokenKind.LeftParen:
                    return Removed("'not' is not a logical operator; use '!'");
            }
        }

        if (Next.Kind == TokenKind.LeftParen)
        {
            if (AggregateFunctions.Find(first.Text) is { } aggregateKind)
            {
                return inCheck
                    ? Report(
                        DiagnosticDescriptors.AggregateNotAllowedHere,
                        first,
                        first.Text,
                        checkedBy,
                        AggregateRefusal.OutsideAQuery
                    )
                    : ParseAggregateCall(first, aggregateKind);
            }

            return inCheck ? RefuseCall()
                : IsFunctionOfLanguage(first.Text) ? ParseLanguageCall(first)
                : ParseDatabaseCall(library: null, first);
        }

        // What follows the name of a parameter is read as what follows any value. A record is read by its members, as a
        // row is (055).
        if (parameterNames.Contains(first.Text) && !IsReadByMember(first))
        {
            said?.Use(first, names);

            return new ParameterExpression(first.Text, Take());
        }

        if (IsReadByMember(first))
        {
            said?.Use(first, names);
        }

        var start = Position;
        var segments = new List<NameSegment> { new(first.Text, Take()) };
        var last = first;

        while (Current.Kind == TokenKind.Dot || (!inCheck && Current.Kind == TokenKind.QuestionDot))
        {
            var isConditional = Current.Kind == TokenKind.QuestionDot;
            Position++;

            if (Current.Kind == TokenKind.Cursor)
            {
                return ExpectMember(
                    new NameExpression(
                        new EquatableArray<NameSegment>([.. segments]),
                        TokenLocation.Between(filePath, first, last)
                    ),
                    _aggregate is { } aggregate && aggregate.Start == start ? aggregate.Kind : null
                );
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                return Fail(Current, "expected a member name after '.'");
            }

            last = Current;
            segments.Add(new NameSegment(last.Text, Take(), isConditional));

            // The first segment is the alias, and a name before '(' is that of a method.
            var methods = Current.Kind == TokenKind.LeftParen ? 1 : 0;

            if (segments.Count - 1 - methods > MaxPathMembers)
            {
                return Fail(
                    last,
                    $"a member path has at most {MaxPathMembers} members after the alias"
                );
            }
        }

        var endsInLength =
            segments.Count > 1
            && last.Text == MethodCatalog.Length
            && Current.Kind != TokenKind.LeftParen;

        return new NameExpression(
            new EquatableArray<NameSegment>([.. segments]),
            TokenLocation.Between(filePath, first, last)
        )
        {
            OldForm = endsInLength ? OldLength(start) : null,
        };
    }

    // What the value that starts here is added to, or taken from.
    private Expression? AddedHere() => _addedTo.Start == Position ? _addedTo.Left : null;

    private Expression? ExpectValue()
    {
        // What a check names is asked of the annotation that holds it; a policy takes a value of the session too.
        if (inCheck)
        {
            // Only a member is tested for 'null'.
            if (ReadsSession && Next is not { Kind: TokenKind.Identifier, Text: "is" })
            {
                cursor?.Expects(new ExpectedSessionValue(IsAfterPrefix: false));
            }

            // After 'in' stands a list of literals.
            if (
                TakesFunctionsInCheck
                && Next is not { Kind: TokenKind.Identifier, Text: "is" }
                && !(
                    Position > 0
                    && tokens[Position - 1] is { Kind: TokenKind.Identifier, Text: "in" }
                )
            )
            {
                cursor?.Expects(
                    new ExpectedCheckFunction(IsAfterPrefix: false)
                    {
                        ArgumentType = _argumentType,
                        AddedTo = AddedHere(),
                    }
                );
            }

            return Fail(Current, "expected a member, a parameter or a literal");
        }

        var opensQuery = Position > 0 && tokens[Position - 1].Kind == TokenKind.LeftParen;

        var followsIn =
            Position > 0 && tokens[Position - 1] is { Kind: TokenKind.Identifier, Text: "in" };

        cursor?.Takes(
            new ExpectedValue(cursor.CurrentScope, opensQuery && parseSubquery is not null)
            {
                IsCollectionOnly = followsIn,
                SoughtBefore = followsIn ? _soughtBefore : null,
                SoughtIn = _searched ?? CollectionAfterIn(),
                ArgumentType = _argumentType,
                AddedTo = AddedHere(),
                AssignedTo = Position == _start ? AssignedTo : null,
                IsCoalesced = Next.Kind == TokenKind.QuestionQuestion,
                AllowsAggregates = parseSubquery is not null,
                AggregatesOfWrite = AggregatesOfWrite,
                HasSession = HasSession,
                ComparedWith = OtherSide(),
                VariesByRow = Place.VariesByRow && Position == _start && EndsAfterCursor(),
                Taken = Position == _start ? Place.TakenNames : [],
                IsTestedForNull = Next is { Kind: TokenKind.Identifier, Text: "is" },
                RefusesMissing = _searched is { IsForKey: true } && !Place.MayBeGuarded,
                StartsPath = Next.Kind is TokenKind.Dot or TokenKind.QuestionDot,
            }
        );

        return Fail(Current, "expected a member, a parameter or a literal");
    }

    private Expression? ExpectMember(Expression receiver, AggregateKind? argumentOf = null)
    {
        // A policy may go on with a value of the session of that module (123).
        if (
            inCheck
            && ReadsSession
            && receiver is NameExpression { Segments: { Count: 1 } segments }
        )
        {
            cursor?.Takes(
                new ExpectedSessionValue(IsAfterPrefix: false)
                {
                    Module = segments[0].Text,
                    IsAfterModule = true,
                }
            );

            return Fail(Current, "expected a member name after '.'");
        }

        cursor?.Takes(
            inCheck
                ? new ExpectedWords([])
                : new ExpectedMember(cursor.CurrentScope, receiver)
                {
                    ComparedWith = OtherSide(),
                    ArgumentOf = parseSubquery is null ? null : argumentOf,
                    Taken =
                        receiver is NameExpression path && StartsAt(path, _start)
                            ? Place.TakenNames
                            : [],
                    IsOfTheRowAlone = Place.ReadsTheRowAlone,
                }
        );

        return Fail(Current, "expected a member name after '.'");
    }

    private bool StartsAt(NameExpression path, int index) =>
        path.Segments[0].Location.TextSpan.Start == tokens[index].Start;

    // Whether nothing goes on from the value at the cursor, which is then the whole of the expression.
    private bool EndsAfterCursor() =>
        Next.Kind
            is TokenKind.Comma
                or TokenKind.Semicolon
                or TokenKind.RightBrace
                or TokenKind.RightParen
                or TokenKind.EndOfFile
        || Next
            is { Kind: TokenKind.Identifier, Text: not ("is" or "in" or "not" or "like" or "as") };

    // The collection after the 'in' or the 'not in' that follows the cursor, where it is a member. What is read after the
    // cursor is of no other use, as in OtherSide.
    private SearchedCollection? CollectionAfterIn()
    {
        var asked = Position;
        var isNegated = Next is { Kind: TokenKind.Identifier, Text: "not" };
        var at = System.Math.Min(asked + (isNegated ? 2 : 1), tokens.Count - 1);

        if (
            asked != _side.Start
            || _side.Left is not null
            || tokens[at] is not { Kind: TokenKind.Identifier, Text: "in" }
        )
        {
            return null;
        }

        Position = at + 1;
        var collection = ParseOperand();
        Position = asked;

        return collection is NameExpression
            ? new SearchedCollection(collection, IsForKey: false)
            : null;
    }

    // What the name at the cursor is compared with, where nothing else of its side is before it: the side before it, or
    // the one after the operator that follows. Nothing is read after the cursor otherwise, so what fails there is of no use.
    private Expression? OtherSide()
    {
        for (var i = _side.Start; i < Position; i++)
        {
            if (
                tokens[i].Kind
                is not (TokenKind.Identifier or TokenKind.Dot or TokenKind.QuestionDot)
            )
            {
                return null;
            }
        }

        if (_side.Left is not null || OperatorAt(Next) is null)
        {
            return _side.Left;
        }

        var asked = Position;
        Position += 2;
        var right = ParseOperand();
        Position = asked;

        return right;
    }

    // What is nested too deeply is left unread.
    private Expression? Nested(System.Func<Expression?> parse)
    {
        if (_nesting == MaxNesting)
        {
            return Fail(Current, $"an expression nests at most {MaxNesting} deep");
        }

        _nesting++;
        var expression = parse();
        _nesting--;

        return expression;
    }

    // 'chain' is how deep the tree of the chain read so far is. Its first link measures what it starts from, and every
    // later one what it adds.
    private Expression? Link(Expression link, ref int chain)
    {
        var children = link.Children.ToList();
        var added = children.Skip(1).Select(x => x.Height()).DefaultIfEmpty(0).Max();
        var start = chain == 0 ? children[0].Height() : chain;

        chain = System.Math.Max(start, added) + 1;

        return chain <= MaxHeight ? link : TooHigh(Current);
    }

    private bool IsReadByMember(Token name) =>
        recordNames?.Contains(name.Text) == true
        && Next.Kind is TokenKind.Dot or TokenKind.QuestionDot;

    // Whether the word can only be a name: not a path, and not a value of the language.
    private bool StartsName() =>
        Current.Kind == TokenKind.Identifier
        && Next.Kind != TokenKind.Dot
        && Current.Text is not ("true" or "false" or "null")
        && (parameterNames.Contains(Current.Text) || !ClauseWords.Contains(Current.Text));

    private bool StartsTest() =>
        OperatorAt(Current) is not null || StartsNullTest() || StartsMembership() || StartsLike();

    private bool StartsNullTest() => IsWord("is") && !StartsNewLineField();

    private bool StartsLike() => !inCheck && IsWord("like") && !StartsNewLineField();

    private T InsideDelimiters<T>(System.Func<T> parse)
    {
        _delimiterDepth++;

        try
        {
            return parse();
        }
        finally
        {
            _delimiterDepth--;
        }
    }

    private bool StartsMembership() =>
        (IsWord("in") && !StartsNewLineField())
        || (
            IsWord("not")
            && !StartsNewLineField()
            && Next.Kind == TokenKind.Identifier
            && Next.Text == "in"
            && (InDelimiters || !ItemEnd.IsNewLine(Current, Next))
        );

    // On a new line outside '(' / '[', a word like 'in', 'is', 'like', 'not', 'as', 'and', or 'or' followed by '=',
    // ':', '.', ';', '}', or end of line names a member, alias, or shape field rather than continuing the previous
    // expression (090). Inside '(' / '[' or a check condition, a new line ends nothing (Rule 4).
    private bool StartsNewLineField() =>
        !InDelimiters
        && Position > 0
        && ItemEnd.IsNewLine(tokens[Position - 1], Current)
        && (
            Next.Kind
                is TokenKind.Equals
                    or TokenKind.Colon
                    or TokenKind.Dot
                    or TokenKind.Semicolon
                    or TokenKind.RightBrace
                    or TokenKind.EndOfFile
            || ItemEnd.IsNewLine(Current, Next)
        );

    private bool IsWord(string word) =>
        Current.Kind == TokenKind.Identifier && Current.Text == word;

    // Consumes the current token and returns where it was.
    private LocationInfo Take()
    {
        var location = TokenLocation.Of(filePath, Current);
        Position++;

        return location;
    }

    private Expression? Fail(Token at, string message) =>
        Report(DiagnosticDescriptors.SyntaxError, at, message);

    private Expression? Removed(string message) =>
        Report(DiagnosticDescriptors.RemovedSyntax, Current, message);

    private Expression? Report(DiagnosticDescriptor descriptor, Token at, params string[] arguments)
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                TokenLocation.Of(filePath, at),
                new EquatableArray<string>(arguments)
            )
        );

        return null;
    }

    // A unit takes no number with an exponent; a check does.
    private bool IsNumberHere(Token token) =>
        token.IsNumber && (inCheck || token.Kind != TokenKind.ExponentNumber);

    private static ArithmeticOperator? AdditiveAt(Token token) =>
        token.Kind switch
        {
            TokenKind.Plus => ArithmeticOperator.Add,
            TokenKind.Minus => ArithmeticOperator.Subtract,
            _ => null,
        };

    private static ArithmeticOperator? MultiplicativeAt(Token token) =>
        token.Kind switch
        {
            TokenKind.Star => ArithmeticOperator.Multiply,
            TokenKind.Slash => ArithmeticOperator.Divide,
            TokenKind.Percent => ArithmeticOperator.Modulo,
            _ => null,
        };

    private static ComparisonOperator? OperatorAt(Token token) =>
        token.Kind switch
        {
            TokenKind.EqualEqual => ComparisonOperator.Equal,
            TokenKind.BangEqual => ComparisonOperator.NotEqual,
            TokenKind.LeftAngle => ComparisonOperator.Less,
            TokenKind.LessEqual => ComparisonOperator.LessOrEqual,
            TokenKind.RightAngle => ComparisonOperator.Greater,
            TokenKind.GreaterEqual => ComparisonOperator.GreaterOrEqual,
            _ => null,
        };

    // The 'member ?? fallback' that 'member ??= fallback' stands for (078). A '?:' is the fallback as a whole, as the
    // long form says in parentheses.
    private static CoalesceExpression? Coalesced(
        Expression member,
        Expression? fallback,
        LocationInfo location
    )
    {
        if (fallback is null)
        {
            return null;
        }

        var operand =
            fallback is ChoiceExpression
                ? new GroupedExpression(fallback, fallback.Location)
                : fallback;

        return new CoalesceExpression(member, operand, location) { IsAssignment = true };
    }

    private static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;
}

/// <summary>Whether a nested query stands in plain parentheses or as the direct argument of an aggregate function.</summary>
internal enum SubqueryRole
{
    Parenthesized,
    Aggregate,

    /// <summary>The query of <c>any(…)</c>, which only asks whether there is a row.</summary>
    Test,
}

/// <summary>Parses a nested query block starting at <paramref name="position"/> for an expression.</summary>
internal delegate (QueryBlockModel? Query, int Position) SubqueryParser(
    int position,
    int nesting,
    SubqueryRole role
);

/// <summary>
/// The diagnostic emitted when a subquery in parentheses or an inline aggregate query appears where nested queries are
/// not allowed.
/// </summary>
internal readonly record struct NestedQueryRefusal(
    DiagnosticDescriptor Descriptor,
    string SubqueryMessage,
    string AggregateMessage
);
