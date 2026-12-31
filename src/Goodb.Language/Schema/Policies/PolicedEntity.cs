using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>An entity whose table has a policy, as the units find it in their statements (041).</summary>
/// <param name="Name">The table.</param>
/// <param name="Binding">The binding of the entity, in full.</param>
/// <param name="TellsCommands">Whether a policy of the table is for one command alone (069).</param>
internal sealed record PolicedEntity(TableRef Name, string Binding, bool TellsCommands)
{
    /// <summary>The table as PostgreSQL statements name it.</summary>
    public string Table { get; } = PostgreSqlRenderer.Instance.QualifyTable(Name);

    /// <summary>The views that read the table, directly or through others (099).</summary>
    public IReadOnlyList<PolicedView> Views { get; init; } = [];

    /// <summary>The same entity, with those of the views that read its table.</summary>
    public PolicedEntity ReadBy(IReadOnlyList<ResolvedView> views) =>
        this with
        {
            Views = [.. views.Where(x => x.Reaches(Name)).Select(x => PolicedView.Of(x, Name))],
        };
}
