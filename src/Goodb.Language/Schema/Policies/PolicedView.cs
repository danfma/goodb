using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>A view that reads a table with a policy (099).</summary>
/// <param name="Name">The view as PostgreSQL statements name it.</param>
/// <param name="Path">The view and those that it reads the table through, named the same way.</param>
internal sealed record PolicedView(string Name, IReadOnlyList<string> Path)
{
    public static PolicedView Of(ResolvedView view, TableRef table) =>
        new(
            Written(view),
            [.. view.PathTo(table).Select(Written).Distinct(StringComparer.Ordinal)]
        );

    private static string Written(ResolvedView view) =>
        PostgreSqlRenderer.Instance.QualifyTable(view.Name);
}
