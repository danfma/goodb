using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A member of an index, as written.</summary>
/// <param name="Name">
/// The member, a <see cref="PartName"/> of a reference (096), the text of <see cref="Call"/> (101), or that of the
/// expression of a migration (106).
/// </param>
/// <param name="Descending">Whether <c>desc</c> follows it.</param>
/// <param name="Location">Where it stands.</param>
internal sealed record IndexMember(string Name, bool Descending, LocationInfo Location)
{
    /// <summary>
    /// The call of a function of the database over members and literals (101), or null for a member by itself. Only
    /// <see cref="Calling"/> gives one, so that <see cref="Name"/> is always its text.
    /// </summary>
    public FunctionExpression? Call { get; private init; }

    /// <summary>
    /// What an extension computes for the row (106), or null for a member with a column and for a call. A schema names the
    /// member, and a migration, which is replayed after the body changed, writes the expression.
    /// </summary>
    public IndexComputation? Computed { get; private init; }

    /// <summary>Whether it is over an expression, and no member with a column: a call, or a computed member.</summary>
    public bool IsExpression => Call is not null || Computed is not null;

    /// <summary>Whether it names one part of a reference alone (096).</summary>
    public bool IsPart => !IsExpression && PartName.PartOf(Name) is not null;

    /// <summary>The names of the entity that it reads: its own, or those in its call or its expression.</summary>
    public IEnumerable<string> ReadNames =>
        Call is { } call ? call.Arguments.OfType<NameExpression>().Select(x => x.Path)
        : Computed is { } computed ? computed.NamesRead
        : [Name];

    /// <summary>The functions that it calls, of the database and of the language.</summary>
    public IEnumerable<FunctionExpression> Calls =>
        Call is { } call ? [call]
        : Computed?.Expression is { } expression
            ? expression.DescendantsAndSelf().OfType<FunctionExpression>()
        : [];

    /// <summary>Whether a migration wrote the expression, which gives the index no name.</summary>
    public bool IsWrittenOut { get; private init; }

    /// <summary>It as a migration writes it.</summary>
    public string InMigration => Computed?.Expression is { } expression ? TextOf(expression) : Name;

    /// <summary>
    /// The columns that the part had when a replay of migrations last saw them; none elsewhere. They give the index its
    /// name once the part has left the key of its target. They are of the equality of the record too: only declarations of
    /// one replay are compared as records.
    /// </summary>
    public EquatableArray<string> HeldColumns { get; init; } = new([]);

    public static IndexMember Calling(
        FunctionExpression call,
        bool descending,
        LocationInfo location
    ) => new(TextOf(call), descending, location) { Call = call };

    /// <summary>An expression, which a migration writes in parentheses (106).</summary>
    public static IndexMember Over(Expression expression, bool descending, LocationInfo location)
    {
        var computed = IndexComputation.Of(expression);

        return new IndexMember(TextOf(computed.Expression!), descending, location)
        {
            Computed = computed,
            IsWrittenOut = true,
        };
    }

    /// <summary>The same as the name of a member that an extension computes.</summary>
    public IndexMember ComputedAs(IndexComputation computed) => this with { Computed = computed };

    /// <summary>The same as the name of a member that has a column, as a computed one that is kept does (116).</summary>
    public IndexMember AsColumn() => this with { Computed = null };

    /// <summary>The same with another call in place of its own.</summary>
    public IndexMember With(FunctionExpression call) =>
        this with
        {
            Name = TextOf(call),
            Call = call,
        };

    /// <summary>It once <paramref name="from"/>, a member of the entity, is called <paramref name="to"/>.</summary>
    public IndexMember WithMemberRenamed(string from, string to) =>
        Call is { } call
            ? With(
                (FunctionExpression)
                    call.WithChildren(x =>
                        x is NameExpression name && name.Path == from
                            ? name with
                            {
                                Segments = new EquatableArray<NameSegment>([
                                    name.Segments[0] with
                                    {
                                        Text = to,
                                    },
                                ]),
                            }
                            : x
                    )
            )
        : Computed is not null
            ? WithNames(x => x.Segments[0].Text == from ? WithSegment(x, 0, to) : x)
        : this with { Name = PartName.WithMemberRenamed(Name, from, to) };

    /// <summary>It once a part of <paramref name="reference"/> is called otherwise, which no call names.</summary>
    public IndexMember WithPartRenamed(string reference, string from, string to) =>
        Computed is not null
            ? WithNames(x =>
                x.Segments.Count > 1
                && x.Segments[0].Text == reference
                && x.Segments[1].Text == from
                    ? WithSegment(x, 1, to)
                    : x
            )
        : Call is null ? this with { Name = PartName.WithPartRenamed(Name, reference, from, to) }
        : this;

    /// <summary>The same with <paramref name="change"/> made to each name that its expression reads (106).</summary>
    public IndexMember WithNames(System.Func<NameExpression, NameExpression> change) =>
        WithExpression(x => x is NameExpression name ? change(name) : x);

    /// <summary>The same with <paramref name="change"/> made to each call.</summary>
    public IndexMember WithCalls(System.Func<FunctionExpression, FunctionExpression> change) =>
        Call is { } call
            ? With(change(call))
            : WithExpression(x => x is FunctionExpression called ? change(called) : x);

    private IndexMember WithExpression(System.Func<Expression, Expression> change)
    {
        if (Computed?.Expression is not { } expression)
        {
            return this;
        }

        var changed = Changed(expression);

        return this with
        {
            // That of a schema goes on with the name of the member.
            Name = IsWrittenOut ? TextOf(changed) : Name,
            Computed = IndexComputation.Of(changed),
        };

        Expression Changed(Expression part) => change(part.WithChildren(Changed));
    }

    private static NameExpression WithSegment(NameExpression name, int place, string text) =>
        name with
        {
            Segments = new EquatableArray<NameSegment>([
                .. name.Segments.Select((x, i) => i == place ? x with { Text = text } : x),
            ]),
        };

    private static string TextOf(Expression expression) => $"({ExpressionText.Of(expression)})";

    /// <summary>The call as GoodbQL writes it.</summary>
    public static string TextOf(FunctionExpression call) =>
        $"{call.Written}({string.Join(", ", call.Arguments.Select(TextOfArgument))})";

    private static string TextOfArgument(Expression argument) =>
        argument switch
        {
            NameExpression x => x.Path,
            LiteralExpression { Kind: LiteralKind.Text } x => TextLiteral.QuoteSchema(x.Text),
            LiteralExpression x => x.Text,
            _ => throw new System.InvalidOperationException(
                $"The call of an index holds no {argument.GetType().Name}."
            ),
        };
}

/// <summary>
/// A declared index (063): <c>@index</c>, <c>@postgres::index</c>, or a <c>@unique</c> with <c>where:</c>, which is a
/// partial unique index and no constraint. It never changes what the model means: nothing that reads a key sees it.
/// </summary>
/// <param name="Members">The members, in the order of the index.</param>
/// <param name="IsUnique">Whether no two rows that the condition takes may share the members.</param>
/// <param name="Where">The condition of the rows that are in it, in GoodbQL, or null.</param>
/// <param name="SqlName">The name of <c>name:</c>, or null for the derived one.</param>
/// <param name="Location">Where the annotation is named.</param>
internal sealed record IndexModel(
    EquatableArray<IndexMember> Members,
    bool IsUnique,
    Expression? Where,
    string? SqlName,
    LocationInfo Location
)
{
    /// <summary>
    /// Whether <see cref="SqlName"/> is derived from a computed member (106), and not written: a migration has to say it, and
    /// two that say the same are one index, as where nothing gives a name.
    /// </summary>
    public bool IsNameDerived { get; init; }

    /// <summary>The condition that is written in SQL, or null.</summary>
    public CheckSql? Sql { get; init; }

    /// <summary>Whether two nulls are one value to it, as <c>distinct_nulls: false</c> says (101).</summary>
    public bool AreNullsSame { get; init; }

    /// <summary>
    /// Whether it is a <c>postgres::no_overlap</c> (108), which PostgreSQL has as an exclusion constraint and its index:
    /// the last two members are the start and the end of a period, and those before are of <c>per:</c>. It is always
    /// <see cref="IsPostgreSqlOnly"/>, and never <see cref="IsUnique"/>: it is the key of nothing.
    /// </summary>
    public bool IsNoOverlap { get; init; }

    /// <summary>The members of <c>per:</c>, of a <see cref="IsNoOverlap"/>.</summary>
    public IEnumerable<IndexMember> Per => Members.Take(Members.Count - 2);

    /// <summary>The start of the period, of a <see cref="IsNoOverlap"/>.</summary>
    public IndexMember Start => Members[Members.Count - 2];

    /// <summary>The end of the period, of a <see cref="IsNoOverlap"/>.</summary>
    public IndexMember End => Members[Members.Count - 1];

    /// <summary>Whether the last day belongs to the period (115), of a <see cref="IsNoOverlap"/> over two days.</summary>
    public bool IncludesEnd { get; init; }

    /// <summary>
    /// Whether it is meant for the rows of every tenant (118). It turns off the warning that it crosses them, and is an
    /// error where there is none to turn off; the SQL and the name are the same.
    /// </summary>
    public bool IsAcrossTenants { get; init; }

    /// <summary>Whether it was written <c>@postgres::index</c>, which SQLite creates nothing for.</summary>
    public bool IsPostgreSqlOnly { get; init; }

    /// <summary>The access method of <c>using:</c>, as written.</summary>
    public string? Method { get; init; }

    /// <summary>The members of <c>include:</c>.</summary>
    public EquatableArray<IndexMember> Include { get; init; } = new([]);

    /// <summary>Whether a message names it without <c>@</c>, as a rule of an entity is written (085).</summary>
    public bool IsNamedAsRule { get; init; }

    /// <summary>Whether it is the <c>primary</c> of a materialized view (099), which is an index there and no key.</summary>
    public bool IsPrimary { get; init; }

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>The parts of references that it names, in the key and in a condition of GoodbQL (096).</summary>
    public IEnumerable<string> NamedParts =>
        Members
            .SelectMany(x => x.IsPart ? [x.Name] : PartName.ReadBy(x.Computed?.Expression))
            .Concat(PartName.ReadBy(Where))
            .Distinct();

    /// <summary>Whether it names a part of a reference (096).</summary>
    public bool NamesAPart => NamedParts.Any();

    /// <summary>Whether a member of the key is a call (101) or a computed member (106).</summary>
    public bool HasExpression => Members.Any(x => x.IsExpression);

    /// <summary>
    /// Whether rows that lack a member are apart from every other row to it, as they are to a constraint: neither an
    /// expression nor <c>distinct_nulls: false</c> (101) says otherwise.
    /// </summary>
    public bool HoldsNullsApart => !HasExpression && !AreNullsSame;

    /// <summary>
    /// The members that it names, in the key, in <c>include:</c> and in a condition of GoodbQL: SQL is not read. That of
    /// <c>reference.part</c> is the reference.
    /// </summary>
    public IEnumerable<string> NamedMembers => WrittenNames.Select(PartName.MemberOf).Distinct();

    /// <summary>The same names as they are written, a <see cref="PartName"/> among them.</summary>
    public IEnumerable<string> WrittenNames =>
        Members
            .SelectMany(x => x.ReadNames)
            .Concat(Include.Select(x => x.Name))
            .Concat(
                Where?.DescendantsAndSelf().OfType<NameExpression>().Select(x => x.Segments[0].Text)
                    ?? []
            );

    /// <summary>The same with <paramref name="change"/> made to each call.</summary>
    public IndexModel WithCalls(System.Func<FunctionExpression, FunctionExpression> change) =>
        HasExpression
            ? this with
            {
                Members = new EquatableArray<IndexMember>([
                    .. Members.Select(x => x.WithCalls(change)),
                ]),
            }
            : this;

    /// <summary>The same, with the columns of the parts that are among <paramref name="columns"/>.</summary>
    public IndexModel HoldingPartColumns(
        IReadOnlyDictionary<string, IReadOnlyList<string>> columns
    ) =>
        this with
        {
            Members = new EquatableArray<IndexMember>([
                .. Members.Select(x =>
                    x.IsPart && columns.TryGetValue(x.Name, out var held)
                        ? x with
                        {
                            HeldColumns = new EquatableArray<string>([.. held]),
                        }
                        : x
                ),
            ]),
        };
}
