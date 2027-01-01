using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Views;

/// <summary>
/// The entities of a project with its views, each with the members that its query selects (099): what units are planned
/// over. Apart from <see cref="ProjectEntities"/>, as a query is planned over the entities, which know nothing of queries.
/// </summary>
internal static class EntitiesWithViews
{
    /// <summary>Gathers the entities, and then plans the query of each view over them.</summary>
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="defaultFunctions">
    /// See <see cref="ProjectEntities.DefaultFunctions"/>; null for those of <see cref="ProjectEntities.Functions"/>.
    /// </param>
    /// <param name="names">Told what the queries of the views name (099); null where nobody asks.</param>
    /// <param name="hasNoSession">See <see cref="ProjectEntities.HasNoSession"/>.</param>
    /// <param name="viewsAloneCall">
    /// Whether the queries of the views alone find <see cref="ProjectEntities.Functions"/>, and what is planned over these
    /// entities has none.
    /// </param>
    /// <param name="withheld">See <see cref="ProjectEntities.Withheld"/>; null where nothing is generated.</param>
    /// <param name="cancellationToken">Looked at before each view.</param>
    public static ProjectEntities Of(
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings,
        FunctionLookup? defaultFunctions = null,
        NameIndex? names = null,
        bool hasNoSession = false,
        bool viewsAloneCall = false,
        WithheldDeclarations? withheld = null,
        CancellationToken cancellationToken = default
    )
    {
        List<SchemaModel> files = [.. schemas];
        var entities = ProjectEntities.Gathered(files, settings, defaultFunctions, names, withheld);

        var declared = files
            .SelectMany(x => x.Views, (schema, view) => new DeclaredView(schema, view))
            .ToList();

        var views = new ViewResolution(entities, names).Resolve(declared, cancellationToken);

        // After the views, which are planned as those of the application are.
        entities.Complete(views, hasNoSession, hasNoFunctions: viewsAloneCall);

        return entities;
    }
}
