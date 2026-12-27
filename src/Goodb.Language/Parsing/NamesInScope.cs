using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What brought a name into a query.</summary>
internal enum NameOrigin
{
    Row,
    Let,
    Lambda,

    /// <summary>The item that each row of an insert from a list is of (055), whose entity is its <c>record</c>.</summary>
    Item,
}

/// <summary>A name that is in scope.</summary>
/// <param name="Text">The name.</param>
/// <param name="Origin">What brought it.</param>
/// <param name="Location">Where it is declared; <see langword="null"/> for the parameter of a lambda.</param>
/// <param name="Entity">For a row of an entity, the entity as it was written.</param>
internal readonly record struct ScopedName(
    string Text,
    NameOrigin Origin,
    LocationInfo? Location = null,
    string? Entity = null
)
{
    /// <summary>For the parameter of a lambda, what the method that takes the lambda is called on.</summary>
    public Expressions.Expression? Over { get; init; }

    /// <summary>Whether it is the row of a <c>left join</c>, which is read with <c>?.</c>.</summary>
    public bool MayHaveNoRow { get; init; }

    /// <summary>For a <c>let</c>, what it names.</summary>
    public Expressions.Expression? Value { get; init; }
}

/// <summary>
/// The names a query writes bare where the parser stands: the aliases of its rows, its <c>let</c> values and the
/// arguments of the lambdas around. A name stands for one thing, in the query and in those inside it.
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

    /// <summary>What a name stands for here, or <see langword="null"/> when the query introduced none of it.</summary>
    public ScopedName? Find(string name)
    {
        var index = _names.FindLastIndex(x => x.Text == name);

        return index < 0 ? null : _names[index];
    }

    /// <summary>Why <paramref name="name"/> cannot be introduced again, or <see langword="null"/>.</summary>
    public string? TakenBecause(string name)
    {
        foreach (var taken in _names)
        {
            if (taken.Text != name)
            {
                continue;
            }

            return taken.Origin switch
            {
                NameOrigin.Row => "a row of the query has it",
                NameOrigin.Let => "a 'let' of the query has it",
                _ => "a lambda around it has it",
            };
        }

        return _functions.Contains(name) ? TakenByFunction : null;
    }
}
