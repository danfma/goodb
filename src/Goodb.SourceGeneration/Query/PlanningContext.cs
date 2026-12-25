using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Query;

/// <summary>What the planners of one query share.</summary>
internal sealed class PlanningContext(
    QueryModel query,
    string module,
    string filePath,
    CatalogEntity root,
    EntityCatalog entities,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics
)
{
    private readonly HashSet<string> _aliases = [query.Alias];

    public QueryModel Query => query;

    public string FilePath => filePath;

    public CatalogEntity Root => root;

    public EntityCatalog Entities => entities;

    public NamingConvention Convention => convention;

    public List<DiagnosticInfo> Diagnostics => diagnostics;

    /// <summary>The caller's values that must not be negative.</summary>
    public List<QueryParameter> NonNegative { get; } = [];

    public int Errors =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    /// <summary>The entity a name stands for, or null after reporting why it is none.</summary>
    public CatalogEntity? Entity(string name)
    {
        var entity = entities.Find(name, module);

        if (entity is null)
        {
            diagnostics.Add(entities.Unresolved(query.Name, filePath, name));
        }

        return entity;
    }

    /// <summary>
    /// The alias in the statement of a source that the query names <paramref name="name"/>. It differs from the name
    /// where a reference of the row, whose join is named after it, is called the same.
    /// </summary>
    public string Alias(string name)
    {
        var isTaken = name != query.Alias && root.Model.References.Any(x => x.Name == name);
        var alias = isTaken ? name + "#2" : name;
        _aliases.Add(alias);

        return alias;
    }

    /// <summary>Reports a problem that is said by the names it is about, with no place in the file.</summary>
    public void Report(DiagnosticDescriptor descriptor, params string[] details) =>
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([query.Name, .. details])
            )
        );
}
