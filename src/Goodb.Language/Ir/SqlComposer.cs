using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Ir;

/// <summary>Which SQL condition clause a conditional fragment introduces (087).</summary>
internal enum ConditionClause
{
    Where,
    Having,

    /// <summary>The filter of one aggregate, which has a parenthesis to close (102).</summary>
    Filter,
}

/// <summary>That at least <paramref name="Least"/> of some clauses are on (102).</summary>
/// <param name="Clauses">The parameters that each of the clauses asks for.</param>
/// <param name="Least">How many of them have to be on.</param>
internal sealed record ClausesOn(IReadOnlyList<IReadOnlyList<string>> Clauses, int Least);

/// <summary>
/// A piece of a statement, fixed at build time. It is part of the command when every parameter in
/// <paramref name="Guards"/> was supplied, and <paramref name="Otherwise"/> takes its place when one was not
/// (016 FR-017).
/// </summary>
/// <param name="Text">The SQL; a <see cref="ConditionKeyword"/> one does not start with its keyword.</param>
/// <param name="Guards">The parameters; empty for a piece that is always there.</param>
/// <param name="Otherwise">What replaces the text.</param>
/// <param name="ConditionKeyword">Whether 'WHERE'/'HAVING' or 'AND' precedes it, depending on what was included before.</param>
/// <param name="StartsConditions">Whether it is the first such piece of its clause, of which a statement may have several.</param>
/// <param name="ConditionDepth">How many active conditional clauses surround this one, so nested clauses keep separate keywords.</param>
internal sealed record SqlFragment(
    string Text,
    IReadOnlyList<string> Guards,
    string Otherwise = "",
    bool ConditionKeyword = false,
    bool StartsConditions = false,
    int ConditionDepth = 0
)
{
    /// <summary>The clause introduced when <see cref="StartsConditions"/> begins a conditional clause (087).</summary>
    public ConditionClause Clause { get; init; } = ConditionClause.Where;

    /// <summary>
    /// The parameters that <see cref="Otherwise"/> itself depends on: those of the condition that the piece is in, which
    /// leaves with all that it holds.
    /// </summary>
    public IReadOnlyList<string> OtherwiseGuards { get; init; } = [];

    /// <summary>What it asks of several clauses, beside <see cref="Guards"/>; null for a piece that asks nothing of them.</summary>
    public ClausesOn? Among { get; init; }

    /// <summary>Whether it depends on parameters.</summary>
    public bool IsConditional => Guards.Count > 0 || Among is not null;

    /// <summary>Every parameter that it, or what replaces it, depends on.</summary>
    public IEnumerable<string> Parameters =>
        Guards.Concat(OtherwiseGuards).Concat(Among?.Clauses.SelectMany(x => x) ?? []);

    /// <summary>
    /// A piece that is there when at least <paramref name="least"/> of <paramref name="clauses"/> are on. Where that is all
    /// of them, their parameters say it.
    /// </summary>
    public static SqlFragment OfClauses(
        string text,
        IReadOnlyList<IReadOnlyList<string>> clauses,
        int least
    ) =>
        least <= 0 ? new SqlFragment(text, [])
        : clauses.Count == least
            ? new SqlFragment(text, clauses.Aggregate((all, x) => MergeGuards(all, x)))
        : new SqlFragment(text, []) { Among = new ClausesOn(clauses, least) };

    /// <summary>Combines two guard sets without duplicates, preserving order.</summary>
    public static IReadOnlyList<string> MergeGuards(
        IReadOnlyList<string> outer,
        IReadOnlyList<string> inner
    ) =>
        outer.Count == 0 ? inner
        : inner.Count == 0 ? outer
        : [.. outer.Concat(inner).Distinct(System.StringComparer.Ordinal)];
}

/// <summary>Collects the fragments of one statement, in textual order.</summary>
internal sealed class SqlComposer
{
    private readonly List<SqlFragment> _fragments = [];
    private readonly StringBuilder _fixed = new();

    /// <summary>Text that is always part of the statement.</summary>
    public SqlComposer Append(string text)
    {
        _fixed.Append(text);
        return this;
    }

    /// <summary>A piece that depends on parameters.</summary>
    public void Append(SqlFragment fragment)
    {
        Flush();
        _fragments.Add(fragment);
    }

    public IReadOnlyList<SqlFragment> Fragments()
    {
        Flush();
        return _fragments;
    }

    /// <summary>Whether any piece appended so far depends on parameters.</summary>
    public bool HasConditionals => _fragments.Any(x => x.IsConditional);

    /// <summary>The whole statement, which only a statement without conditional pieces has.</summary>
    public string FixedText()
    {
        var fragments = Fragments();

        if (fragments.Any(x => x.IsConditional))
        {
            throw new System.InvalidOperationException("The statement has conditional fragments.");
        }

        return string.Concat(fragments.Select(x => x.Text));
    }

    private void Flush()
    {
        if (_fixed.Length == 0)
        {
            return;
        }

        _fragments.Add(new SqlFragment(_fixed.ToString(), []));
        _fixed.Clear();
    }
}
