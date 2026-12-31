using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A member of an index, as written.</summary>
/// <param name="Name">
/// The member, a <see cref="PartName"/> of a reference (096), or the text of <see cref="Call"/> (101).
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

    /// <summary>Whether it names one part of a reference alone (096).</summary>
    public bool IsPart => Call is null && PartName.PartOf(Name) is not null;

    /// <summary>The names of the entity that it reads: its own, or those among the arguments of its call.</summary>
    public IEnumerable<string> ReadNames =>
        Call is { } call ? call.Arguments.OfType<NameExpression>().Select(x => x.Path) : [Name];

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
            : this with
            {
                Name = PartName.WithMemberRenamed(Name, from, to),
            };

    /// <summary>It once a part of <paramref name="reference"/> is called otherwise, which no call names.</summary>
    public IndexMember WithPartRenamed(string reference, string from, string to) =>
        Call is null
            ? this with
            {
                Name = PartName.WithPartRenamed(Name, reference, from, to),
            }
            : this;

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
        Members.Where(x => x.IsPart).Select(x => x.Name).Concat(PartName.ReadBy(Where)).Distinct();

    /// <summary>Whether it names a part of a reference (096).</summary>
    public bool NamesAPart => NamedParts.Any();

    /// <summary>Whether a member of the key is a call (101).</summary>
    public bool HasCall => Members.Any(x => x.Call is not null);

    /// <summary>
    /// Whether rows that lack a member are apart from every other row to it, as they are to a constraint: neither a call
    /// nor <c>distinct_nulls: false</c> (101) says otherwise.
    /// </summary>
    public bool HoldsNullsApart => !HasCall && !AreNullsSame;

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
        HasCall
            ? this with
            {
                Members = new EquatableArray<IndexMember>([
                    .. Members.Select(x => x.Call is { } call ? x.With(change(call)) : x),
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
