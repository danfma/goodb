using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// A piece of a statement, fixed at build time. It is part of the command when every parameter in
/// <paramref name="Guards"/> was supplied, and <paramref name="Otherwise"/> takes its place when one was not
/// (016 FR-017).
/// </summary>
/// <param name="Text">The SQL; a <see cref="ConditionKeyword"/> one does not start with its keyword.</param>
/// <param name="Guards">The parameters; empty for a piece that is always there.</param>
/// <param name="Otherwise">What replaces the text.</param>
/// <param name="ConditionKeyword">Whether 'WHERE' or 'AND' precedes it, depending on what was included before.</param>
/// <param name="StartsConditions">Whether it is the first such piece of its 'WHERE', of which a statement may have several.</param>
internal sealed record SqlFragment(
    string Text,
    IReadOnlyList<string> Guards,
    string Otherwise = "",
    bool ConditionKeyword = false,
    bool StartsConditions = false
);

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

    /// <summary>The whole statement, which only a statement without conditional pieces has.</summary>
    public string FixedText()
    {
        var fragments = Fragments();

        if (fragments.Any(x => x.Guards.Count > 0))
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
