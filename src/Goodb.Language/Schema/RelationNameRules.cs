using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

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
            .Shared(EntityDeclarations.FirstOfEach(schemas))
            .Where(x => x.IsValid)
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => DatabaseLowering.TablesOf(x, convention))
            // What the database names of an external table is not for this project to take.
            .Where(x => !x.Table.IsExternal);

        return tables.SelectMany((x, owner) => names.Add(owner, x.Entity, x.Table));
    }
}
