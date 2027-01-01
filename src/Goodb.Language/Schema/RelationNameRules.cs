using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>ORM032 for the names that the tables of several files take (<see cref="RelationNames"/>).</summary>
internal static class RelationNameRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var names = new RelationNames(database, runsOnPostgreSql: !database.IsSqliteAlone());

        // Each file holds what its references reach, so it builds its tables alone. It is given the functions that its
        // indexes call, which another file may declare: an index whose call is not known has no name to compare (101).
        var tables = ModuleFunctions
            .Shared(EntityDeclarations.FirstOfEach(schemas), convention, database)
            .Where(x => x.IsValid)
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => DatabaseLowering.TablesOf(x, convention))
            // What the database names of an external table is not for this project to take.
            .Where(x => !x.Table.IsExternal);

        return tables.SelectMany((x, owner) => names.Add(owner, x.Entity, x.Table));
    }

    /// <summary>
    /// The same for the indexes of the materialized views (099), which no table has: PostgreSQL alone makes them.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> OfViews(
        IReadOnlyList<ResolvedView> views,
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        if (settings.Database.IsSqliteAlone() || views.All(x => x.Indexes.Count == 0))
        {
            return [];
        }

        var names = new RelationNames(settings.Database, runsOnPostgreSql: true);

        var tables = schemas
            .Where(x => x.IsValid)
            .SelectMany(x => DatabaseLowering.TablesOf(x, settings.Naming))
            .Where(x => !x.Table.IsExternal)
            .ToList();

        // What the tables have twice is said of them.
        for (var i = 0; i < tables.Count; i++)
        {
            names.Add(i, tables[i].Entity, tables[i].Table);
        }

        return views.SelectMany((x, i) => names.AddView(tables.Count + i, x)).ToList();
    }
}
