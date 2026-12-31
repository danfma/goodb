using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// A <c>where</c>, <c>skip</c> or <c>take</c> of a query while it is read: its <c>when</c> leaves it out, so it has to
/// name each parameter whose missing value the clause cannot take (016 FR-013, 100).
/// </summary>
/// <param name="text">The clause as it is written, without its <c>when</c>.</param>
/// <param name="guards">The parameters that its <c>when</c> names.</param>
/// <param name="used">The parameters that it reads, but for those of a query with a <c>when</c> of its own.</param>
/// <param name="needed">Those of <paramref name="used"/> outside what <c>??</c> and <c>is null</c> take as missing.</param>
internal sealed class OmissibleClause(
    string text,
    IReadOnlyList<string> guards,
    IReadOnlyList<ParameterExpression> used,
    IReadOnlyList<ParameterExpression> needed
)
{
    private readonly HashSet<string> _missing = [];

    /// <summary>The parameters that its <c>when</c> names.</summary>
    public IReadOnlyList<string> Guards => guards;

    /// <summary>The first use of a parameter that its <c>when</c> has to name and does not, or null.</summary>
    public ParameterExpression? Unguarded => used.FirstOrDefault(x => _missing.Contains(x.Name));

    /// <summary>The clause with the <c>when</c> that it needs.</summary>
    public string Corrected =>
        $"{text} when {string.Join(" && ", guards.Concat(used.Select(x => x.Name).Where(_missing.Contains)).Distinct())}";

    /// <summary>Whether the clause reads <paramref name="parameter"/> where nothing says what a missing value is.</summary>
    public bool IsValueNeeded(string parameter) => needed.Any(x => x.Name == parameter);

    /// <summary>
    /// Notes that the clause needs the value of <paramref name="parameter"/>. False where the clause does not write the
    /// parameter itself, but reads what was made of it before.
    /// </summary>
    public bool Needs(string parameter)
    {
        if (used.All(x => x.Name != parameter))
        {
            return false;
        }

        _missing.Add(parameter);

        return true;
    }
}
