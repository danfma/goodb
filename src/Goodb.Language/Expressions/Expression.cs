using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A boolean expression or one of its operands, as written (016 FR-020): each node keeps its location, and any
/// node can be replaced with <c>with</c>.
/// </summary>
internal abstract record Expression(LocationInfo Location)
{
    /// <summary>The expressions this one is made of.</summary>
    public virtual IEnumerable<Expression> Children => [];

    /// <summary>Whether it reads a member of another entity, as <c>alias.reference.member</c> does.</summary>
    public bool Navigates =>
        DescendantsAndSelf().OfType<NameExpression>().Any(x => x.Segments.Count > 2);

    /// <summary>
    /// Whether it reads a query in parentheses, an aggregate function, or one item of a map, which is a join of its own.
    /// </summary>
    public bool ReadsCollection =>
        DescendantsAndSelf()
            .Any(x => x is SubqueryExpression or ItemExpression or AggregateCallExpression);

    /// <summary>The expression without the parentheses written around it.</summary>
    public Expression Unwrapped => this is GroupedExpression group ? group.Inner.Unwrapped : this;

    /// <summary>Whether a value of it is the word <c>null</c>: it is it, or a branch of its <c>? :</c> is (052).</summary>
    public virtual bool YieldsNull => false;

    /// <summary>The same expression with each of the expressions it is made of replaced by what
    /// <paramref name="map"/> gives for it. Literals and parameters that a list holds stay as they are.</summary>
    public virtual Expression WithChildren(System.Func<Expression, Expression> map) => this;

    /// <summary>The levels of the tree from here down.</summary>
    public int Height() => 1 + Children.Select(x => x.Height()).DefaultIfEmpty(0).Max();

    /// <summary>What tells two nodes of one kind apart besides their parts.</summary>
    protected abstract string Detail { get; }

    /// <summary>The conditions joined by <c>&amp;&amp;</c> here; parentheses keep theirs together.</summary>
    public IEnumerable<Expression> Conjuncts() =>
        this is LogicalExpression { Operator: LogicalOperator.And } and
            ? and.Left.Conjuncts().Concat(and.Right.Conjuncts())
            : [this];

    /// <summary>This expression and every part of it, each before its own parts.</summary>
    /// <remarks>An iterator inside another for each level would pass every node up through all of them, and a long
    /// condition is as deep as it is long.</remarks>
    public IEnumerable<Expression> DescendantsAndSelf()
    {
        var pending = new Stack<Expression>();
        pending.Push(this);

        while (pending.Count > 0)
        {
            var next = pending.Pop();
            yield return next;

            foreach (var child in next.Children.Reverse())
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>Whether both say the same, wherever they are written and with whatever parentheses.</summary>
    public bool IsSameAs(Expression other)
    {
        var one = Unwrapped;
        var two = other.Unwrapped;

        return one.GetType() == two.GetType()
            && one.Detail == two.Detail
            && one.Children.Count() == two.Children.Count()
            && one.Children.Zip(two.Children, (x, y) => x.IsSameAs(y)).All(x => x);
    }
}

internal enum LogicalOperator
{
    And,
    Or,
}

internal enum ComparisonOperator
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
}

internal static class ComparisonOperators
{
    public static string Symbol(this ComparisonOperator comparison) =>
        comparison switch
        {
            ComparisonOperator.Equal => "==",
            ComparisonOperator.NotEqual => "!=",
            ComparisonOperator.Less => "<",
            ComparisonOperator.LessOrEqual => "<=",
            ComparisonOperator.Greater => ">",
            ComparisonOperator.GreaterOrEqual => ">=",
            _ => throw new System.NotSupportedException($"Unknown comparison: {comparison}"),
        };
}

internal enum ArithmeticOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
}

internal enum LiteralKind
{
    Text,
    Number,
    Boolean,
}

internal sealed record LogicalExpression(
    LogicalOperator Operator,
    Expression Left,
    Expression Right,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => Operator.ToString();

    public override IEnumerable<Expression> Children => [Left, Right];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Left = map(Left),
            Right = map(Right),
        };
}

internal sealed record NotExpression(Expression Operand, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Operand];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
        };
}

/// <summary>
/// A query that was refused where none may be. It stands for a value only while what is around it is read: what the
/// parser returns has none, and only what a completion is told of the text before the cursor may.
/// </summary>
internal sealed record RefusedQueryExpression(LocationInfo Location) : Expression(Location)
{
    protected override string Detail => string.Empty;
}

/// <summary>Authored parentheses. They are part of the tree so that a <c>check</c> is written back as it was.</summary>
internal sealed record GroupedExpression(Expression Inner, LocationInfo Location)
    : Expression(Location)
{
    public override bool YieldsNull => Inner.YieldsNull;

    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Inner];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Inner = map(Inner),
        };
}

/// <summary><c>+ - * / %</c> between two values; the location is the operator's.</summary>
internal sealed record ArithmeticExpression(
    Expression Left,
    ArithmeticOperator Operator,
    Expression Right,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => Operator.ToString();

    public override IEnumerable<Expression> Children => [Left, Right];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Left = map(Left),
            Right = map(Right),
        };
}

/// <summary>Unary <c>-</c> before something that is not a number literal.</summary>
internal sealed record NegationExpression(Expression Operand, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Operand];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
        };
}

internal enum BitOperator
{
    And,
    Or,
}

internal enum PrefixOperator
{
    Plus,
    Complement,
}

/// <summary><c>&amp;</c> or <c>|</c> between two whole numbers, which only a <c>check</c> writes.</summary>
internal sealed record BitExpression(
    Expression Left,
    BitOperator Operator,
    Expression Right,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => ArithmeticTranslator.Symbol(Operator);

    public override IEnumerable<Expression> Children => [Left, Right];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Left = map(Left),
            Right = map(Right),
        };
}

/// <summary><c>+</c> or <c>~</c> before a value, which only a <c>check</c> writes.</summary>
internal sealed record PrefixExpression(
    PrefixOperator Operator,
    Expression Operand,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => ArithmeticTranslator.Symbol(Operator);

    public override IEnumerable<Expression> Children => [Operand];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
        };
}

/// <summary><c>receiver.Method(arguments)</c>; the location is the method's name.</summary>
internal sealed record CallExpression(
    Expression Receiver,
    string Method,
    EquatableArray<Expression> Arguments,
    LocationInfo Location
) : Expression(Location)
{
    /// <summary>
    /// Whether it was written <c>x in receiver</c>, which asks a collection what <c>Contains</c> does and asks a text
    /// nothing.
    /// </summary>
    public bool IsMembership { get; init; }

    /// <summary>Whether it was written after <c>?.</c>.</summary>
    public bool IsConditional { get; init; }

    /// <summary>What it is written as now, where it is a form that was removed (105).</summary>
    public OldForm? OldForm { get; init; }

    /// <summary>The word that a message names it by.</summary>
    public string Written =>
        IsMembership ? "in"
        : Method == MethodCatalog.ContainsKey ? LanguageFunctions.HasKey.Name
        : Method;

    protected override string Detail => Method;

    public override IEnumerable<Expression> Children => [Receiver, .. Arguments];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Receiver = map(Receiver),
            Arguments = new EquatableArray<Expression>([.. Arguments.Select(map)]),
        };
}

/// <summary>
/// <c>.name</c> after something that is not itself a name, as in <c>a.title.Trim().Length</c>; the location is the
/// property's name.
/// </summary>
internal sealed record PropertyExpression(Expression Receiver, string Name, LocationInfo Location)
    : Expression(Location)
{
    /// <summary>Whether it was written after <c>?.</c>.</summary>
    public bool IsConditional { get; init; }

    /// <summary>What it is written as now, where it is the <c>.Length</c> that was removed (105).</summary>
    public OldForm? OldForm { get; init; }

    protected override string Detail => Name;

    public override IEnumerable<Expression> Children => [Receiver];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Receiver = map(Receiver),
        };
}

/// <summary><c>receiver[key]</c>, one item of a <c>Map</c> (047); the location is from its <c>[</c> to its <c>]</c>.</summary>
internal sealed record ItemExpression(Expression Receiver, Expression Key, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Receiver, Key];

    /// <summary>
    /// Unwraps a chain of bracketed keys (<c>root[k1]…[kn]</c>) into its root expression and ordered keys.
    /// </summary>
    public (Expression Root, EquatableArray<Expression> Keys) UnwrapChain()
    {
        var keys = new List<Expression>();
        var current = (Expression)this;

        while (current is ItemExpression next)
        {
            keys.Add(next.Key);
            current = next.Receiver;
        }

        keys.Reverse();

        return (current, new EquatableArray<Expression>([.. keys]));
    }

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Receiver = map(Receiver),
            Key = map(Key),
        };
}

/// <summary>The type that <c>as</c> gives a value (092).</summary>
/// <param name="Type">The value type, which is the base of a scalar.</param>
/// <param name="Scalar">The scalar, or null for a type of the language.</param>
/// <param name="CSharp">The C# type of the user that the scalar has, or null.</param>
internal sealed record CastTarget(GoodbType Type, string? Scalar, CSharpType? CSharp);

/// <summary>
/// <c>document["k1"]…["kn"] as Type</c>, reading a typed optional value inside a <c>Json</c> document (089), or without
/// keys <c>value as Type</c>, another type for a value (092); the location spans from <c>as</c> to the type name.
/// </summary>
internal sealed record JsonValueExpression(
    Expression Document,
    EquatableArray<Expression> Keys,
    string TypeName,
    LocationInfo TypeLocation,
    LocationInfo Location
) : Expression(Location)
{
    /// <summary>What the name of the type means where there is no key, or null where it means no type.</summary>
    public CastTarget? Target { get; init; }

    protected override string Detail => TypeName;

    public override IEnumerable<Expression> Children => [Document, .. Keys];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Document = map(Document),
            Keys = new EquatableArray<Expression>([.. Keys.Select(map)]),
        };
}

/// <summary>
/// <c>instant in zone name</c>, what the clocks of a time zone show at an instant (093); the location is that of the word
/// <c>in</c>.
/// </summary>
internal sealed record InZoneExpression(Expression Instant, Expression Zone, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Instant, Zone];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Instant = map(Instant),
            Zone = map(Zone),
        };
}

/// <summary><c>operand like pattern</c>; the location is the word's.</summary>
internal sealed record LikeExpression(Expression Operand, Expression Pattern, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Operand, Pattern];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
            Pattern = map(Pattern),
        };
}

/// <summary><c>null</c> as a branch of a <c>? :</c>, which takes its type from the other one (052, 113).</summary>
internal sealed record NullExpression(LocationInfo Location) : Expression(Location)
{
    /// <summary>What is said of one that stands alone where no value is assigned.</summary>
    public const string Misplaced =
        "'null' is a value only where one is assigned, or as a branch of a '? :'";

    public override bool YieldsNull => true;

    protected override string Detail => string.Empty;
}

/// <summary><c>condition ? then : otherwise</c>; the location is the <c>?</c>.</summary>
internal sealed record ChoiceExpression(
    Expression Condition,
    Expression Then,
    Expression Otherwise,
    LocationInfo Location
) : Expression(Location)
{
    public override bool YieldsNull => Then.YieldsNull || Otherwise.YieldsNull;

    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Condition, Then, Otherwise];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Condition = map(Condition),
            Then = map(Then),
            Otherwise = map(Otherwise),
        };
}

/// <summary><c>left ?? right</c>; the location is the operator's.</summary>
internal sealed record CoalesceExpression(Expression Left, Expression Right, LocationInfo Location)
    : Expression(Location)
{
    /// <summary>Whether it was written as <c>??=</c> rather than <c>??</c> (078).</summary>
    public bool IsAssignment { get; init; }

    protected override string Detail => string.Empty;

    public override IEnumerable<Expression> Children => [Left, Right];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Left = map(Left),
            Right = map(Right),
        };
}

/// <summary>A comparison; its location is the operator's.</summary>
internal sealed record ComparisonExpression(
    Expression Left,
    ComparisonOperator Operator,
    Expression Right,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => Operator.ToString();

    public override IEnumerable<Expression> Children => [Left, Right];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Left = map(Left),
            Right = map(Right),
        };
}

/// <summary><c>is null</c>, or <c>is not null</c> when negated.</summary>
internal sealed record NullTestExpression(Expression Operand, bool Negated, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => Negated.ToString();

    public override IEnumerable<Expression> Children => [Operand];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
        };
}

/// <summary>
/// <c>in</c>, or <c>not in</c> when negated. The list is either <paramref name="Parameter"/> or the literal
/// <paramref name="Items"/>; the location is the operator's.
/// </summary>
internal sealed record MembershipExpression(
    Expression Operand,
    ParameterExpression? Parameter,
    EquatableArray<LiteralExpression> Items,
    bool Negated,
    LocationInfo Location
) : Expression(Location)
{
    protected override string Detail => Negated.ToString();

    public override IEnumerable<Expression> Children =>
        Parameter is null ? [Operand, .. Items] : [Operand, Parameter];

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Operand = map(Operand),
        };
}

/// <summary>One part of a dotted name; <paramref name="IsConditional"/> says it follows <c>?.</c>.</summary>
internal sealed record NameSegment(string Text, LocationInfo Location, bool IsConditional = false)
{
    /// <summary>
    /// The alias (035) that stands at <see cref="Location"/> where <see cref="Text"/> is the entity it names; null
    /// where the name written is <see cref="Text"/>.
    /// </summary>
    public string? AliasName { get; init; }
}

/// <summary>A query in parentheses, or directly inside an aggregate function (026, 087).</summary>
internal sealed record SubqueryExpression(QueryBlockModel Query, LocationInfo Location)
    : Expression(Location)
{
    /// <summary>Whether this query is the direct argument of an aggregate function (087).</summary>
    public bool IsOfAggregate { get; init; }

    /// <summary>
    /// The name that a <c>let</c> gave to this query, where it is a source by that name (098); null where it is written.
    /// It is planned among the names of the <c>let</c>, so what it is made of is read there and not here.
    /// </summary>
    public NameExpression? ReadBy { get; init; }

    // Its location is part of it, so two queries are never taken to say the same.
    protected override string Detail => Location.ToString();

    // Those written in the block, whose own parts are theirs: listing them here too would visit each of them again for
    // every query around it.
    public override IEnumerable<Expression> Children =>
        ReadBy is { } name ? [name]
        : SourcePath is { } path ? Query.Written.Prepend(path)
        : Query.Written;

    /// <summary>Those that are outside of the loop of the query: its source and its <c>let</c>s before it (107).</summary>
    public IEnumerable<Expression> ReadOnce =>
        ReadBy is { } name
            ? [name]
            : Query
                .LetsBefore.Select(x => x.Value)
                .Concat(Query.SourceQueries)
                .Concat(SourcePath is { } path ? [path] : []);

    private NameExpression? SourcePath =>
        Query.SourceSegments.Count > 1 || Query.IsLetSource
            ? new NameExpression(Query.SourceSegments, Location)
            : null;

    /// <summary>The query that is read once its <c>let</c>s before the <c>from</c> are in scope (107).</summary>
    public SubqueryExpression WithoutLetsBefore() =>
        this with
        {
            Query = Query with { LetsBefore = new EquatableArray<LetClause>([]) },
        };

    /// <summary>
    /// What it is made of but for its <c>where</c>, <c>skip</c> and <c>take</c>, which have a <c>when</c> of their own (102):
    /// what is around the query answers for the rest of it.
    /// </summary>
    public IEnumerable<Expression> PartsWithoutWhen =>
        ReadBy is { } name ? [name] : Query.WrittenWithoutWhen;
}

/// <summary>
/// A call of an aggregate function (087): <c>count(c.orders)</c>, <c>sum(from o in c.orders select o.total)</c>.
/// </summary>
/// <param name="Kind">Which aggregate function is called.</param>
/// <param name="Argument">The collection, <c>let</c> name, or query passed to it.</param>
/// <param name="Location">The whole call.</param>
internal sealed record AggregateCallExpression(
    AggregateKind Kind,
    Expression Argument,
    LocationInfo Location
) : Expression(Location)
{
    public string Name => AggregateFunctions.NameOf(Kind);

    /// <summary>What was written of an argument that has the word <c>each</c>; null for any other argument.</summary>
    public EachArgument? Each { get; init; }

    /// <summary>The type that a cast around the call asks for, or null.</summary>
    public GoodbType? AskedType { get; init; }

    /// <summary>
    /// The call as the schema has it. A member may be named <c>each</c>: where <paramref name="isCollection"/> says that
    /// the path is a collection itself, it is the argument, and not the query that the parser read in it.
    /// </summary>
    /// <remarks>
    /// Each caller says what a collection is to it: the planner, what it can open; the editor, what has a value to
    /// aggregate.
    /// </remarks>
    public AggregateCallExpression ReadBy(System.Func<NameExpression, bool> isCollection) =>
        Each?.Path is { } path && isCollection(path)
            ? this with
            {
                Argument = path,
                Each = null,
            }
            : this;

    public override IEnumerable<Expression> Children => [Argument];

    protected override string Detail => Name;

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Argument = map(Argument),
        };
}

/// <summary>An argument of an aggregate function that has the word <c>each</c>, as it was written (087).</summary>
/// <param name="Text">The text, for what is said of it.</param>
/// <param name="Path">
/// The path of <c>collection.each.member</c>, whose query is then the argument; null where it is anything else.
/// </param>
internal sealed record EachArgument(string Text, NameExpression? Path);

/// <summary>A dotted name: a member path from an alias, a member in a <c>check</c>, or a <c>with</c> binding.</summary>
internal sealed record NameExpression(EquatableArray<NameSegment> Segments, LocationInfo Location)
    : Expression(Location)
{
    /// <summary>What it is written as now, where it ends in a <c>.Length</c> that no member is (105).</summary>
    public OldForm? OldForm { get; init; }

    /// <summary>
    /// Whether the body of a computed member (106) wrote it, so that the unit that reads the member does not read it itself.
    /// </summary>
    public bool IsOfBody { get; init; }

    /// <summary>
    /// The same as an item of a list that its last name names: what a removed <c>.Length</c> is now has no name, so it is
    /// told with that one (105).
    /// </summary>
    public NameExpression NamedByItself() =>
        this with
        {
            OldForm = OldForm?.Named(LanguageFunctions.Length.Name),
        };

    /// <summary>The name as it is written.</summary>
    public string Path =>
        string.Concat(
            Segments.Select(
                (x, i) =>
                    i == 0 ? x.Text
                    : x.IsConditional ? "?." + x.Text
                    : "." + x.Text
            )
        );

    protected override string Detail => Path;

    /// <summary>The path of the first <paramref name="count"/> names of this one.</summary>
    public NameExpression UpTo(int count) =>
        this with
        {
            Segments = new EquatableArray<NameSegment>([.. Segments.Take(count)]),
        };

    /// <summary>Whether it reads a member of the row of that alias; a name alone never does.</summary>
    public bool ReadsMemberOf(string alias) => Segments.Count > 1 && Segments[0].Text == alias;
}

/// <summary>A parameter, or what stands where only one can.</summary>
internal sealed record ParameterExpression(string Name, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => Name;
}

/// <summary>
/// A call of a function: of the language (105), as <c>upper(x)</c> and <c>std.upper(x)</c>, or of the database (042),
/// as <c>unaccent(x)</c> and <c>module.unaccent(x)</c>; a <c>check</c> writes none.
/// </summary>
/// <param name="Library">What stands before the <c>.</c>, the library or the module; null for a name alone.</param>
/// <param name="Name">The name of the function.</param>
/// <param name="Arguments">The arguments, in the order written.</param>
/// <param name="Location">The whole call.</param>
internal sealed record FunctionExpression(
    string? Library,
    string Name,
    EquatableArray<Expression> Arguments,
    LocationInfo Location
) : Expression(Location)
{
    /// <summary>Whether <c>::</c> was written where a module takes a <c>.</c> (049), which a <c>@default</c> refuses.</summary>
    public bool UsesColons { get; init; }

    /// <summary>Whether it is a function of the language (105) whose name stands alone, without <c>std.</c>.</summary>
    public bool IsNamedAlone { get; init; }

    /// <summary>The name as it is written.</summary>
    public string Written => Library is null || IsNamedAlone ? Name : Library + "." + Name;

    /// <summary>Whether it calls a function of the database (042), and none of the library of the language.</summary>
    public bool IsOfTheDatabase => Library != LanguageFunctions.Library;

    public override IEnumerable<Expression> Children => Arguments;

    protected override string Detail => Written;

    public override Expression WithChildren(System.Func<Expression, Expression> map) =>
        this with
        {
            Arguments = new EquatableArray<Expression>([.. Arguments.Select(map)]),
        };
}

/// <summary>A literal; <paramref name="Text"/> is its value, without quotes and with escapes decoded.</summary>
internal sealed record LiteralExpression(LiteralKind Kind, string Text, LocationInfo Location)
    : Expression(Location)
{
    protected override string Detail => Kind + ":" + Text;
}

/// <summary>
/// <c>session.name</c> (041, 105), or <c>module.session.name</c> (123): a value that the session holds.
/// </summary>
internal sealed record SessionExpression(SessionName Value, LocationInfo Location)
    : Expression(Location)
{
    public const string Library = "session";

    public const string Prefix = Library + ".";

    /// <summary>As it is written.</summary>
    public string Written => Value.Written;

    /// <summary>The same words as the path of a row, for where the first of them names one.</summary>
    public NameExpression AsPath() =>
        new(
            new EquatableArray<NameSegment>([
                .. Written.Split('.').Select(x => new NameSegment(x, Location)),
            ]),
            Location
        );

    protected override string Detail => Written;
}
