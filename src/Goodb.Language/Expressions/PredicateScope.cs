using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A typed operand, ready for SQL, and the member it reads, if it reads one.</summary>
internal sealed record Operand(SqlExpr Sql, GoodbType Type, PropertyModel? Member = null)
{
    /// <summary>The parameter or binding the value comes from, if it is one.</summary>
    public string? Input { get; init; }

    /// <summary>The C# type of the user of a value that reads no member, as a parameter or a <c>Max</c> (045).</summary>
    public CSharpType? Converted { get; init; }

    /// <summary>The C# type of the user that the value has, or null for that of the type.</summary>
    public CSharpType? CSharp => Converted ?? Member?.CSharp;

    /// <summary>The scalar that the value is declared or cast with, where no member that it reads says it (092).</summary>
    public string? Scalar { get; init; }

    /// <summary>The scalar that the value is of, or null for a value of a type of the language.</summary>
    public string? ScalarName => Scalar ?? Member?.Scalar ?? CSharp?.Scalar;

    /// <summary>
    /// Whether it is written in the unit, or is one or the other of two that are, and so is of any C# type over its base.
    /// </summary>
    public bool IsLiteral { get; init; }

    /// <summary>The type as a message names it: as the member that it reads does, or the type itself.</summary>
    public string TypeName => Member?.TypeName ?? Type.Name;

    /// <summary>The type as the user declared it, where a message tells a value from a key (#240).</summary>
    public string DeclaredType => TypeName == Type.Name ? ScalarName ?? TypeName : TypeName;

    /// <summary>The GoodbQL type name with a trailing <c>?</c> when nullable, for hovers and diagnostics.</summary>
    public string TypeDescription => Type.Name + (CanBeNull ? "?" : string.Empty);

    /// <summary>Whether it may have no value, and why.</summary>
    public Absence Absence { get; init; } = Absence.None;

    /// <summary>Whether it may have no value.</summary>
    public bool CanBeNull => Absence.IsPossible;

    /// <summary>Whether it is an aggregate that already has the type that the cast around it asks for.</summary>
    public bool HasAskedType { get; init; }

    /// <summary>
    /// Whether it is the body of a computed member (106), which is in parentheses for what may stand beside it. That of a
    /// function (103) is known by its call.
    /// </summary>
    public bool IsBody { get; init; }

    /// <summary>What it is, when it is a whole number computed from literals alone.</summary>
    public decimal? Constant { get; init; }

    /// <summary>
    /// The columns, when it is a composite key (040) and no one value: <see cref="Sql"/> is then that of the first.
    /// </summary>
    public CompositeValue? Key { get; init; }

    /// <summary>Rebinds this operand to a hoisted or exported column, preserving its stored type and C# converter.</summary>
    public Operand AsColumn(string alias, string columnName) =>
        this with
        {
            Sql = new ColumnExpr(alias, columnName, StoredColumn.TypeOf(Sql, Type)),
            Member = null,
            Scalar = ScalarName,
            Converted = CSharp,
            Input = null,
        };

    /// <summary>
    /// The C# type of a value of <paramref name="type"/> that is one or the other of two (045): theirs where both are of
    /// one, or one of them is a literal. A value of a wider type than the base is none that the converter takes.
    /// </summary>
    public static CSharpType? CSharpOfEither(Operand first, Operand second, GoodbType type) =>
        CSharpOfBoth(first, second) is { } common && common.Base == type.Name ? common : null;

    /// <summary>The scalar of a value that is one or the other of two (092), by the rule of its C# type.</summary>
    public static string? ScalarOfEither(Operand first, Operand second, GoodbType type)
    {
        var typed = first.IsLiteral ? second : first;

        var isOfOne = first.IsLiteral || second.IsLiteral || first.ScalarName == second.ScalarName;

        return isOfOne && typed.Type == type ? typed.ScalarName : null;
    }

    private static CSharpType? CSharpOfBoth(Operand first, Operand second) =>
        first.IsLiteral ? second.CSharp
        : second.IsLiteral ? first.CSharp
        : first.CSharp is { } type && second.CSharp is { } other && type.Agrees(other) ? type
        : null;
}

/// <summary>An extra column carried by a reference read from a row beyond its <see cref="EntityKeyType"/> parts.</summary>
/// <param name="Column">The referenced column name on the target entity.</param>
/// <param name="Value">The column operand (guarded when the reference is optional).</param>
internal readonly record struct CarriedKeyColumn(string Column, Operand Value);

/// <summary>
/// A key as an expression reads it (single-part primary key, composite primary key, or alternate <c>by (…)</c> key):
/// the entity whose key it is, its generated key type, each column operand of it, and what column of the target table
/// each one matches (040, 086).
/// </summary>
internal sealed record CompositeValue(
    CatalogEntity Entity,
    EntityKeyType KeyType,
    IReadOnlyList<Operand> Parts,
    IReadOnlyList<string> Held
)
{
    public KeyIdentity Identity => new(Entity, KeyType.Name);

    /// <summary>
    /// Guard columns that determine whether an optional reference holding this key is present (non-empty for optional
    /// references whose key columns include required shared members or multiple nullable shared members).
    /// </summary>
    public IReadOnlyList<ColumnExpr> PresenceGuards { get; init; } = [];

    /// <summary>First own (unshared) key part name to suggest in diagnostics when compared with a plain value (086).</summary>
    public string? SuggestedPart { get; init; }

    /// <summary>
    /// Additional columns carried by a reference read from a row beyond <see cref="KeyType"/>'s parts (such as a
    /// shared column beside a primary key in <c>unique(tenant_id, id)</c>), used to verify shared parts on copy (040).
    /// </summary>
    public IReadOnlyList<CarriedKeyColumn> ExtraParts { get; init; } = [];

    /// <summary>
    /// The member path on <see cref="Entity"/> for each part in <see cref="Parts"/>, preserving alternate keys (086, 087).
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>>? PartPaths { get; init; }

    /// <summary>
    /// Whether this key does not hold as many columns as <see cref="KeyType"/> requires, such as a partial alternate-key
    /// prefix carried by a group key (086, 087).
    /// </summary>
    public bool IsPartial => Parts.Count != KeyType.Parts.Count;

    /// <summary>The part that holds what <paramref name="held"/> says, or null.</summary>
    public Operand? Part(string held)
    {
        for (var i = 0; i < Held.Count; i++)
        {
            if (Held[i] == held)
            {
                return Parts[i];
            }
        }

        return null;
    }

    /// <summary>
    /// The part that holds <paramref name="held"/>, including extra columns carried by a copied reference beyond its
    /// <see cref="KeyType"/> parts.
    /// </summary>
    public Operand? CarriedPart(string held)
    {
        if (Part(held) is { } part)
        {
            return part;
        }

        foreach (var extra in ExtraParts)
        {
            if (extra.Column == held)
            {
                return extra.Value;
            }
        }

        return null;
    }
}

/// <summary>What the names, parameters and literals of an expression mean where it is written.</summary>
internal abstract class PredicateScope(List<DiagnosticInfo> diagnostics)
{
    private int _skippableParts;

    protected List<DiagnosticInfo> Diagnostics { get; } = diagnostics;

    /// <summary>The databases of the project, which decide what it is told (<see cref="DiagnosticInfo.IsToldFor"/>).</summary>
    protected abstract TargetDatabase Database { get; }

    /// <summary>
    /// Why reading a value inside a <c>Json</c> is refused in this scope (089), or <see langword="null"/> when allowed.
    /// </summary>
    public virtual string? JsonReadRefusal => null;

    /// <summary>
    /// Where the functions and the computed members (106) that are read here are looked for, or null where none is read.
    /// </summary>
    public virtual CallSite? Site => null;

    /// <summary>Whether what is read is written here, and not in the body of what is called or read.</summary>
    public virtual bool IsOwnText => true;

    /// <summary>Whether this is around a body that is judged by itself, and not one that a unit calls (103).</summary>
    public virtual bool JudgesBody => false;

    /// <summary>Whether what is read now is a part that is computed only sometimes (<see cref="Skippable"/>).</summary>
    protected bool IsSkippable => _skippableParts > 0;

    /// <summary>The parameters that the conditions around what is read now have shown to be there (#423).</summary>
    protected virtual ImmutableHashSet<string> Shown { get; set; } = [];

    /// <summary>Whether the enclosing unit can declare parameters (false in migration data statements).</summary>
    public virtual bool HasParameters => true;

    /// <summary>Whether an expression names a collection of values (037), which has methods of its own.</summary>
    public virtual bool IsValueCollection(Expression receiver) => false;

    /// <summary>The collection with a table that the path names (048), or null.</summary>
    public virtual ReferenceModel? TableCollectionOf(Expression receiver) => null;

    /// <summary>Whether a collection with a table holds the value or key that the call seeks.</summary>
    public virtual Operand? Holds(
        CallExpression call,
        string member,
        ValueCollectionSearch search
    ) => null;

    /// <summary>
    /// The key sought in a <c>Map</c> whose keys are not the text of a value in SQL, bound as the text that names it; or
    /// null after reporting why it cannot be.
    /// </summary>
    public virtual SqlExpr? MapKey(Expression key, GoodbType type)
    {
        Invalid(key.Location, $"a {type.Name} key is not sought here");

        return null;
    }

    /// <summary>Whether an expression here can aggregate a collection, which a message can then advise.</summary>
    protected virtual bool ReadsCollections => false;

    /// <summary>
    /// Whether the expression becomes part of a table definition, where each database computes it as it is written.
    /// </summary>
    public virtual bool IsDefinition => false;

    /// <summary>
    /// Whether it is the expression of an index (106), which says what the body of a computed member was found to be: it was
    /// judged there, where a value that is there may stand before <c>??</c>, and any value may be tested for <c>null</c>.
    /// </summary>
    public virtual bool IsOfAnIndexKey => false;

    /// <summary>
    /// Whether a schema may hold the expression: a definition, the expression of an index, and the body of a computed member,
    /// which has one SQL in the index over it and in the queries that it serves (106, 126).
    /// </summary>
    public virtual bool IsHeldBySchema => IsDefinition || IsOfAnIndexKey;

    /// <summary>Whether a definition is written for PostgreSQL alone, so that SQLite says nothing of it (077).</summary>
    public virtual bool IsForPostgreSqlAlone => false;

    /// <summary>
    /// Whether a change of case is told of what SQLite makes of it. A schema says it apart (124), since any warning among
    /// the problems of its model would leave it unread.
    /// </summary>
    public virtual bool WarnsOfCase => true;

    /// <summary>
    /// Returns <see cref="GoodbType.Json"/> or <see cref="GoodbType.JsonText"/> when <paramref name="receiver"/>
    /// resolves to a JSON value without emitting diagnostics or parameter binds (089); otherwise <see langword="null"/>.
    /// </summary>
    public virtual GoodbType? JsonTypeOf(Expression receiver) => null;

    /// <summary>Whether '??' of two values of <paramref name="type"/> is written here.</summary>
    public virtual bool TakesFallbackOf(GoodbType type) => true;

    /// <summary>
    /// What says that the row a name stands for is there, or <see langword="null"/> when it names no row that may be
    /// missing.
    /// </summary>
    public virtual Operand? RowPresence(NameExpression name) => null;

    /// <summary>
    /// A column that every row of an entity has a value in, of the row that the path leads to (106); null after reporting
    /// that it has none.
    /// </summary>
    public virtual Operand? PresenceOfRow(NameExpression row) => null;

    /// <summary>
    /// The column of a computed member that the table of a row keeps (116), or null where it is not kept and its body is
    /// written.
    /// </summary>
    public virtual SqlExpr? KeptColumnOf(NameExpression row, string member) => null;

    /// <summary>Whether what a method is called on is a collection.</summary>
    public virtual bool IsCollection(Expression receiver) => false;

    /// <summary>Whether what a <c>[key]</c> reads is an element of a collection of entities (047).</summary>
    public virtual bool IsEntityItem(ItemExpression item) => false;

    /// <summary>
    /// An item of a map that is rows of its own (047), with the members that are read of it, if any.
    /// </summary>
    public virtual Operand? Item(ItemExpression item, IReadOnlyList<NameSegment> path) =>
        NotRead(item);

    /// <summary>What says that the row of an item of entities is there.</summary>
    public virtual Operand? ItemPresence(ItemExpression item) => NotRead(item);

    /// <summary>Whether an expression names a collection of values that an entity holds (047).</summary>
    public virtual bool IsReadValues(Expression collection) => false;

    /// <summary><c>Contains</c> or <c>ContainsKey</c> of a collection of values that an entity holds (047).</summary>
    public virtual Operand? SearchValues(CallExpression call) => NotRead(call);

    /// <summary>An aggregate function over a collection or query (087).</summary>
    public virtual Operand? Aggregate(AggregateCallExpression call)
    {
        Report(
            DiagnosticDescriptors.AggregateNotAllowedHere,
            call.Location,
            call.Name,
            "a definition",
            AggregateRefusal.OutsideAQuery
        );

        return null;
    }

    /// <summary>
    /// Reads a part of an expression that is computed only sometimes, as a branch of a <c>? :</c> is, until the result is
    /// disposed of: what is computed once for the row would be computed always (103).
    /// </summary>
    public SkippablePart Skippable(bool isSkippable = true) => new(this, isSkippable);

    /// <summary>
    /// Reads <paramref name="part"/> of <paramref name="whole"/> with what that shows to be there (#423), until the result is
    /// disposed of.
    /// </summary>
    public ShownPart Showing(Expression part, Expression whole) =>
        Showing(ShownPresence.To(part, whole));

    /// <summary>Reads what follows with the parameters <paramref name="shown"/> known to be there, until the result is disposed of.</summary>
    public ShownPart Showing(ImmutableHashSet<string> shown) => new(this, shown);

    /// <summary>Whether a condition around what is read now has shown that the parameter is there (#423).</summary>
    public bool IsShown(string parameter) => Shown.Contains(parameter);

    /// <summary>
    /// Reads a value that is written more than once (103), so that each place has the same one: where it may be another
    /// one each time it is computed, it is computed once, in a place of its own.
    /// </summary>
    /// <param name="name">What names it.</param>
    /// <param name="read">Reads it; null after reporting why there is none.</param>
    /// <param name="refuse">Told why it cannot be computed once.</param>
    /// <param name="isReadAgain">
    /// Whether it is written more than once, where only the value says it; null where it is.
    /// </param>
    public virtual Operand? ReadOnce(
        string name,
        System.Func<Operand?> read,
        System.Action<string> refuse,
        System.Func<Operand, bool>? isReadAgain = null
    )
    {
        if (read() is not { } value)
        {
            return null;
        }

        if (!SqlInspect.MayChange(value.Sql) || isReadAgain?.Invoke(value) == false)
        {
            return value;
        }

        var place = IsSkippable
            ? "in a part of an expression that is not always computed, as a side of '? :', '??', '&&' and '||'"
            : "here";

        refuse(place + PureAdvice.For(SqlInspect.KeptByPure(value.Sql)));

        return null;
    }

    /// <summary>
    /// Whether nothing is wrong with a value that no body reads (103), which is told; the statement has nothing of it.
    /// </summary>
    public virtual bool AcceptsUnread(System.Func<Operand?> read) => read() is not null;

    /// <summary>
    /// What <paramref name="read"/> gives. Where it gives nothing and <paramref name="isMeant"/> holds,
    /// <paramref name="message"/> is told in place of what it told (#434): what is right is read once, and is never asked.
    /// </summary>
    public Operand? ReadOr(
        System.Func<Operand?> read,
        System.Func<bool> isMeant,
        LocationInfo location,
        string message
    )
    {
        var before = Diagnostics.Count;

        if (read() is { } operand)
        {
            return operand;
        }

        var told = Diagnostics.Skip(before).ToList();
        var holds = HoldsUnread(isMeant);
        Diagnostics.RemoveRange(before, Diagnostics.Count - before);

        if (holds)
        {
            Invalid(location, message);
        }
        else
        {
            Diagnostics.AddRange(told);
        }

        return null;
    }

    // False where nothing is asked of what is not read, as in the body of a function that was judged before.
    private bool HoldsUnread(System.Func<bool> isMeant)
    {
        var holds = false;

        AcceptsUnread(() =>
        {
            holds = isMeant();

            return null;
        });

        return holds;
    }

    /// <summary>
    /// Whether the module declares a function of the name, which then comes before that of the language (105). The parser
    /// of a unit knows it, and that of a migration does not: there what is declared depends on the line. Where the calls are told
    /// apart before (<see cref="Schema.LanguageCalls"/>), as in an index, no name of the language is asked for again: it is false.
    /// </summary>
    public virtual bool DeclaresFunction(string name) => false;

    /// <summary>
    /// A call of a function of the database (042), or of one that is written in GoodbQL (103). A unit and the body of a
    /// function write one, and the others say that there is none here.
    /// </summary>
    public virtual Operand? DatabaseCall(FunctionExpression call, PredicateTranslator translator)
    {
        Report(
            DiagnosticDescriptors.FunctionNotCalledHere,
            call.Location,
            call.Written,
            "a definition",
            ReasonsOfNoCall.MayChange
        );

        return null;
    }

    /// <summary>Told that a name after a value is that of a computed member (106).</summary>
    public virtual void SaysMember(LocationInfo location, WrittenFunction member) { }

    /// <summary>Whether a parameter of the unit is a list of values of the type.</summary>
    public virtual bool IsListOf(string parameter, string element) => false;

    /// <summary>A query in parentheses where a value is expected.</summary>
    public virtual Operand? Subquery(SubqueryExpression subquery) => NotRead(subquery);

    private Operand? NotRead(Expression expression)
    {
        Report(
            DiagnosticDescriptors.UnsupportedForm,
            expression.Location,
            "a collection is not read here"
        );

        return null;
    }

    /// <summary>
    /// Whether a name or a parameter stands for a composite key, which only a comparison, a test for null, 'order by',
    /// 'let' and an assignment take.
    /// </summary>
    public virtual bool IsKey(Expression expression) => false;

    /// <summary>An example member access for a composite key where one value is expected (087), or <see langword="null"/>.</summary>
    public virtual string? ExampleKeyPart(Expression expression) => null;

    /// <summary>A value of the session (041), or <see langword="null"/> after reporting why it is not read here.</summary>
    public virtual Operand? Session(SessionExpression value)
    {
        Report(
            DiagnosticDescriptors.SessionValueNotAllowed,
            value.Location,
            $"'{value.Written}' is read in 'policy', '@default' and units alone"
        );

        return null;
    }

    /// <summary>The member, binding or alias path, or <see langword="null"/> after reporting why it is none.</summary>
    public abstract Operand? Name(NameExpression name);

    /// <summary>Whether a name ends in a member that every value of a type has, as <c>Length</c>, and in none of the schema.</summary>
    public virtual bool EndsInValueMember(NameExpression name) => false;

    public abstract Operand? Parameter(ParameterExpression parameter);

    /// <summary>The one value that says whether the parameter is missing (052). A key of several columns is not read whole.</summary>
    public virtual Operand? Presence(ParameterExpression parameter) => Parameter(parameter);

    /// <summary>A parameter after <c>in</c>; the operand has the type of its values.</summary>
    public abstract Operand? ListParameter(ParameterExpression parameter);

    public abstract Operand Literal(LiteralExpression literal, GoodbType type);

    /// <summary>
    /// Reports each value written in <paramref name="value"/>, alone or as a branch of a choice, that the
    /// <c>@one_of</c> of <paramref name="member"/> does not list. A <c>check</c> may say what it likes.
    /// </summary>
    public virtual void RequireListed(PropertyModel member, Expression value) { }

    /// <summary>
    /// Reports each value written in <paramref name="value"/>, alone or as a branch of a choice, that the column of
    /// <paramref name="member"/>, which it is assigned to, would refuse or round (079).
    /// </summary>
    public virtual void RequireFitting(PropertyModel member, Expression value) { }

    /// <summary>
    /// Reports two sides of <paramref name="comparison"/>, an operator or a <c>.method</c>, that say the same, and
    /// returns whether it did. A <c>check</c> may say what it likes.
    /// </summary>
    public virtual bool ReportsSelfComparison(
        Expression left,
        Expression right,
        string comparison,
        LocationInfo location
    ) => false;

    /// <summary>
    /// Reports a literal that cannot be a value of <paramref name="expected"/>, the type of what
    /// <paramref name="member"/> holds when it is compared with a member.
    /// </summary>
    public virtual void Refused(
        LiteralExpression literal,
        GoodbType? expected,
        PropertyModel? member
    )
    {
        var written = literal.Kind == LiteralKind.Text ? $"\"{literal.Text}\"" : literal.Text;
        var advice = literal.Kind == LiteralKind.Text ? "; pass it as a parameter" : string.Empty;

        // Where no type is expected, only a number beyond the range of its own type is refused.
        var type = member?.TypeName ?? (expected ?? LiteralTypes.NaturalType(literal.Text)).Name;

        Invalid(literal.Location, $"{written} is not a value of type {type}{advice}");
    }

    /// <summary>The unit or entity that diagnostics name.</summary>
    protected abstract string Subject { get; }

    /// <summary>Reports an instant that meets a wall-clock time (ORM048).</summary>
    public void Mixed(Operand left, Operand right, LocationInfo location)
    {
        // A member is named before an input, and of two members the instant before the wall-clock time.
        var isSwapped =
            left.Member is null == right.Member is null
                ? left.Type.Name != "DateTime"
                : left.Member is null;

        var (first, second) = isSwapped ? (right, left) : (left, right);

        Report(
            DiagnosticDescriptors.MixedDateTimeTypes,
            location,
            Subject,
            first.TypeName,
            first.Member?.Name ?? first.Input ?? "a value",
            second.TypeName,
            second.Member?.Name ?? second.Input ?? "a value"
        );
    }

    /// <summary>Reports a comparison that <paramref name="type"/> does not support.</summary>
    public abstract void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    );

    /// <summary>
    /// The two sides with what the caller gave read as text of the member's type, or <see langword="null"/> when they
    /// are no such pair. A document is bound as its text.
    /// </summary>
    public virtual (Operand Left, Operand Right)? BoundAsText(Operand left, Operand right) => null;

    /// <summary>
    /// Reports a value that may be missing because a parameter is (052), where it would be compared or searched for,
    /// and returns whether it did. A <c>check</c> has no parameter.
    /// </summary>
    public virtual bool RefusesMissing(Operand operand, LocationInfo location) => false;

    /// <summary>The text of the unit that an operand is, or null where it is not such a constant.</summary>
    public virtual string? ConstantText(Operand operand) => null;

    /// <summary>
    /// Has generated code judge the name of a time zone (093) before anything is sent, where the zone may be a value
    /// that the caller or the session gives. True where that is known here, so that the SQL needs no guard; false for
    /// any other, and for a binding, which may hold what the database computes.
    /// </summary>
    public virtual bool TryJudgeZoneBeforeSend(Operand zone) => false;

    /// <summary>Whether the parameter is declared <c>name: Type?</c>.</summary>
    public virtual bool MayBeMissing(ParameterExpression parameter) => false;

    /// <summary>Reports two sides whose types do not compare.</summary>
    public virtual void Incomparable(
        Operand left,
        Operand right,
        LocationInfo location,
        string problem
    ) => Invalid(location, problem);

    public virtual void Invalid(LocationInfo location, string message) =>
        Report(DiagnosticDescriptors.InvalidOperand, location, message);

    public void Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] arguments
    ) => Report(new DiagnosticInfo(descriptor, location, new EquatableArray<string>(arguments)));

    public void Report(DiagnosticInfo problem)
    {
        if (problem.IsToldFor(Database))
        {
            Diagnostics.Add(problem);
        }
    }

    /// <summary>Reports the segment at which a path of <paramref name="name"/> stops resolving.</summary>
    protected void ReportPath(NameExpression name, NavigationFailure failure, string unitName)
    {
        // The path starts after the alias.
        var segment = name.Segments[failure.Segment + 1];

        if (failure.Keyless is { } keyless)
        {
            Report(
                DiagnosticDescriptors.JoinWithoutSingleKey,
                segment.Location,
                unitName,
                segment.Text,
                keyless.Name
            );

            return;
        }

        switch (failure.Reference)
        {
            case null:
                Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    segment.Location,
                    unitName,
                    segment.Text,
                    failure.Owner.Name
                );

                break;
            case ReferenceKind.Ref:
                Invalid(
                    segment.Location,
                    $"'{segment.Text}' is a relationship of entity '{failure.Owner.Name}'; compare a member of it, such as '{segment.Text}.id'"
                );

                break;
            default:
                var written = new NameExpression(
                    new([.. name.Segments.Take(failure.Segment + 2)]),
                    name.Location
                ).Path;

                var advice = ReadsCollections
                    ? $"; ask about it with an aggregate, such as 'any({written})'"
                    : ", which is not read here";

                Invalid(segment.Location, $"'{segment.Text}' is a collection{advice}");

                break;
        }
    }

    /// <summary>The reading of a part that is computed only sometimes, which ends where it is disposed of.</summary>
    internal readonly struct SkippablePart : System.IDisposable
    {
        private readonly PredicateScope _scope;
        private readonly int _parts;

        internal SkippablePart(PredicateScope scope, bool isSkippable)
        {
            _scope = scope;
            _parts = isSkippable ? 1 : 0;
            _scope._skippableParts += _parts;
        }

        public void Dispose() => _scope._skippableParts -= _parts;
    }

    /// <summary>The reading of a part to which a condition shows that parameters are there, which ends where it is disposed of.</summary>
    internal readonly struct ShownPart : System.IDisposable
    {
        private readonly PredicateScope _scope;
        private readonly ImmutableHashSet<string> _around;

        internal ShownPart(PredicateScope scope, ImmutableHashSet<string> shown)
        {
            _scope = scope;
            _around = scope.Shown;
            _scope.Shown = _around.Union(shown);
        }

        public void Dispose() => _scope.Shown = _around;
    }
}
