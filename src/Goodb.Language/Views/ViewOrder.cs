using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Views;

/// <summary>A view as its file declares it.</summary>
/// <param name="Schema">The file.</param>
/// <param name="Model">The view, without its members.</param>
internal sealed record DeclaredView(SchemaModel Schema, EntityModel Model)
{
    public string FullName => $"{Schema.ModuleName}.{Model.Name}";
}

/// <summary>A view that reads itself.</summary>
/// <param name="View">The first of those that read each other.</param>
/// <param name="Through">The others, in the order that they read each other.</param>
internal sealed record ViewCycle(DeclaredView View, IReadOnlyList<DeclaredView> Through);

/// <summary>Puts each view after those that it reads, and finds those that read themselves (099).</summary>
/// <param name="meant">The view that a module means by a name, or null.</param>
internal sealed class ViewOrder(Func<string, string, DeclaredView?> meant)
{
    private readonly List<DeclaredView> _ordered = [];

    private readonly List<ViewCycle> _cycles = [];

    private readonly HashSet<string> _finished = new(StringComparer.Ordinal);

    // Those being visited, from the first to the one that is read last.
    private readonly List<DeclaredView> _path = [];

    /// <summary>The views given, each after those that it reads; one that reads itself too.</summary>
    public IReadOnlyList<DeclaredView> Ordered => _ordered;

    public IReadOnlyList<ViewCycle> Cycles => _cycles;

    public void Add(DeclaredView view)
    {
        if (_finished.Contains(view.FullName))
        {
            return;
        }

        var before = _path.FindIndex(x => x.FullName == view.FullName);

        if (before >= 0)
        {
            _cycles.Add(new ViewCycle(view, [.. _path.Skip(before + 1)]));

            return;
        }

        _path.Add(view);

        if (view.Model.View?.Query is { } query)
        {
            foreach (var read in NamesIn(query.Body).Distinct())
            {
                if (meant(read, view.Schema.ModuleName) is { } other)
                {
                    Add(other);
                }
            }
        }

        _path.RemoveAt(_path.Count - 1);
        _finished.Add(view.FullName);
        _ordered.Add(view);
    }

    // What the 'from' and the joins of the query name, and those of the queries inside it.
    private static IEnumerable<string> NamesIn(QueryBlockModel block) =>
        block
            .Clauses.OfType<JoinClause>()
            .Select(x => x.Entity?.Text)
            .OfType<string>()
            .Prepend(block.Source)
            .Concat(
                block.Expressions.OfType<SubqueryExpression>().SelectMany(x => NamesIn(x.Query))
            );
}
