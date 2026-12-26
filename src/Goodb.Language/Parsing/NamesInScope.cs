using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What brought a name into a query.</summary>
internal enum NameOrigin
{
    Row,
    Let,
    Lambda,
}

/// <summary>
/// The names a query writes bare where the parser stands: the aliases of its rows, its <c>let</c> values and the
/// arguments of the lambdas around. A name stands for one thing, in the query and in those inside it.
/// </summary>
internal sealed class NamesInScope
{
    /// <summary>Why a name of a unit cannot be that of a function of the module (042).</summary>
    public const string TakenByFunction = "a function of the module has it";

    private readonly List<(string Name, NameOrigin Origin)> _names = [];
    private readonly HashSet<string> _functions = new(System.StringComparer.Ordinal);

    /// <summary>Where the scope is now, to forget later what was introduced after it.</summary>
    public int Mark => _names.Count;

    /// <summary>The names that the functions of the module have (042), which stay taken in every unit.</summary>
    public void Reserve(IEnumerable<string> functions) => _functions.UnionWith(functions);

    public void Introduce(string name, NameOrigin origin) => _names.Add((name, origin));

    public void ForgetSince(int mark) => _names.RemoveRange(mark, _names.Count - mark);

    public void Clear() => _names.Clear();

    public bool IsRow(string name) => _names.Contains((name, NameOrigin.Row));

    public bool IsLet(string name) => _names.Contains((name, NameOrigin.Let));

    /// <summary>Why <paramref name="name"/> cannot be introduced again, or <see langword="null"/>.</summary>
    public string? TakenBecause(string name)
    {
        foreach (var (taken, origin) in _names)
        {
            if (taken != name)
            {
                continue;
            }

            return origin switch
            {
                NameOrigin.Row => "a row of the query has it",
                NameOrigin.Let => "a 'let' of the query has it",
                _ => "a lambda around it has it",
            };
        }

        return _functions.Contains(name) ? TakenByFunction : null;
    }
}
