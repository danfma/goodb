using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What brought a name into a query.</summary>
internal enum NameOrigin
{
    Row,
    Let,

    /// <summary>The item that each row of an insert from a list is of (055), whose entity is its <c>record</c>.</summary>
    Item,

    /// <summary>The group introduced by <c>group … by … into g</c> (087).</summary>
    Group,
}

/// <summary>A name that is in scope.</summary>
/// <param name="Text">The name.</param>
/// <param name="Origin">What brought it.</param>
/// <param name="Location">Where it is declared.</param>
/// <param name="Entity">For a row of an entity, the entity as it was written.</param>
internal readonly record struct ScopedName(
    string Text,
    NameOrigin Origin,
    LocationInfo? Location = null,
    string? Entity = null
)
{
    /// <summary>For a row over a collection or <c>let</c> source, the source expression it reads from.</summary>
    public Expressions.Expression? Over { get; init; }

    /// <summary>For a row of several queries (098), those queries.</summary>
    public IReadOnlyList<Expressions.SubqueryExpression>? Queries { get; init; }

    /// <summary>Whether it is the row of a <c>left join</c>, which is read with <c>?.</c>.</summary>
    public bool MayHaveNoRow { get; init; }

    /// <summary>For a <c>let</c>, what it names.</summary>
    public Expressions.Expression? Value { get; init; }

    /// <summary>
    /// For a <c>let</c> of a query, or of the name of one, that query (098). It is found where the <c>let</c> is written,
    /// so a name that stands for itself, or for a later one, has none.
    /// </summary>
    public Expressions.SubqueryExpression? Query { get; init; }

    /// <summary>For a <c>let</c>, whether it stands before the <c>from</c> of its query, outside of its loop (107).</summary>
    public bool IsBeforeFrom { get; init; }

    /// <summary>For a <c>let</c>, how many queries are the source of others in what it names (098).</summary>
    public int SourceQueries { get; init; }

    /// <summary>For a <see cref="NameOrigin.Group"/>, the clause that declared its rows and keys (087).</summary>
    public GroupClause? Group { get; init; }

    /// <summary>For a <see cref="NameOrigin.Group"/>, the names visible right before <c>group</c> (087).</summary>
    public IReadOnlyList<ScopedName>? PreGroupNames { get; init; }
}

/// <summary>
/// The names a query writes bare where the parser stands: the aliases of its rows and its <c>let</c> values. A name
/// stands for one thing, in the query and in those inside it.
/// </summary>
internal sealed class NamesInScope
{
    /// <summary>Why a name of a unit cannot be that of a function of the module (042).</summary>
    public const string TakenByFunction = "a function of the module has it";

    private readonly List<ScopedName> _names = [];
    private readonly HashSet<string> _functions = new(System.StringComparer.Ordinal);

    /// <summary>Where the scope is now, to forget later what was introduced after it.</summary>
    public int Mark => _names.Count;

    /// <summary>The names that the functions of the module have (042), which stay taken in every unit.</summary>
    public void Reserve(IEnumerable<string> functions) => _functions.UnionWith(functions);

    public void Introduce(ScopedName name) => _names.Add(name);

    public void ForgetSince(int mark) => _names.RemoveRange(mark, _names.Count - mark);

    public void Clear() => _names.Clear();

    /// <summary>The names in scope now.</summary>
    public IReadOnlyList<ScopedName> Snapshot() => [.. _names];

    public bool IsRow(string name) =>
        _names.Exists(x => x.Text == name && x.Origin == NameOrigin.Row);

    public bool IsLet(string name) =>
        _names.Exists(x => x.Text == name && x.Origin == NameOrigin.Let);

    public bool IsGroup(string name) =>
        _names.Exists(x => x.Text == name && x.Origin == NameOrigin.Group);

    /// <summary>Whether <paramref name="name"/> was in scope before a group that is in scope now (087).</summary>
    public bool WasBeforeGroup(string name) =>
        _names.Exists(x => x.PreGroupNames?.Any(y => y.Text == name) == true);

    /// <summary>
    /// What <paramref name="name"/>, written alone as the source of a query, stands for: a group, a <c>let</c> or a row;
    /// or <see langword="null"/>, where it is none of them.
    /// </summary>
    public NameOrigin? OriginOfSource(string name) =>
        IsGroup(name) ? NameOrigin.Group
        : IsLet(name) ? NameOrigin.Let
        : IsRow(name) ? NameOrigin.Row
        : null;

    /// <summary>
    /// Ends the names introduced in the current query block since <paramref name="blockMark"/> and introduces the
    /// group alias in their place, keeping outer query aliases intact (087).
    /// </summary>
    public void EnterGroup(int blockMark, ScopedName group)
    {
        _names.RemoveRange(blockMark, _names.Count - blockMark);
        _names.Add(group);
    }

    /// <summary>Why <paramref name="name"/> is already taken outside the current block (before <paramref name="blockMark"/>), or <see langword="null"/>.</summary>
    public string? TakenBefore(int blockMark, string name)
    {
        for (var i = 0; i < blockMark && i < _names.Count; i++)
        {
            if (_names[i].Text == name)
            {
                return Reason(_names[i].Origin);
            }
        }

        return _functions.Contains(name) ? TakenByFunction : null;
    }

    /// <summary>What a name stands for here, or <see langword="null"/> when the query introduced none of it.</summary>
    public ScopedName? Find(string name)
    {
        var index = _names.FindLastIndex(x => x.Text == name);

        return index < 0 ? null : _names[index];
    }

    /// <summary>Whether a schema declares a <c>function</c> of this name.</summary>
    public bool IsFunction(string name) => _functions.Contains(name);

    /// <summary>Why <paramref name="name"/> cannot be introduced again, or <see langword="null"/>.</summary>
    public string? TakenBecause(string name)
    {
        foreach (var taken in _names)
        {
            if (taken.Text != name)
            {
                continue;
            }

            return Reason(taken.Origin);
        }

        return _functions.Contains(name) ? TakenByFunction : null;
    }

    private static string Reason(NameOrigin origin) =>
        origin switch
        {
            NameOrigin.Row => "a row of the query has it",
            NameOrigin.Let => "a 'let' of the query has it",
            NameOrigin.Group => "a group of the query has it",
            _ => "an item of the query has it",
        };
}
