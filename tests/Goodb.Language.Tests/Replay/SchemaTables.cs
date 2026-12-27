using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Replay;

// The tables that the schema of a project declares, held against those that migrations give.
internal static class SchemaTables
{
    /// <summary>What one of the two has and the other has not, one to a line; empty when they are the same.</summary>
    public static string Difference(string project, IReadOnlyList<SchemaModel> replayed)
    {
        var files = RepositorySchemas
            .FilesOf(project)
            .Select(x => (x, File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))))
            .ToList();

        var declared = SchemaReader.ReadAll(files, NamingConvention.SnakeCase);

        var expected = Told(declared);
        var actual = Told(replayed);

        return string.Join(
            "\n",
            expected
                .Except(actual)
                .Select(x => "lacks " + x)
                .Concat(actual.Except(expected).Select(x => "has " + x))
        );
    }

    // The session values, and the policy of each table that has one (041).
    private static IEnumerable<string> Isolated(
        IReadOnlyList<SchemaModel> modules,
        DatabaseTables database
    ) =>
        modules
            .SelectMany(module =>
                module.Sessions.Select(x =>
                    $"session {module.ModuleName}.{x.Name}: {x.DslType} {x.Setting}"
                )
            )
            .Distinct()
            .Concat(
                database
                    .Tables.Where(x => x.Policies.Count > 0)
                    .Select(x =>
                        PostgreSqlRenderer.Instance.Render(
                            new AddPolicyStatement(x.Table, x.Policies)
                        )
                    )
            );

    // What both databases are told to make, and which columns count the writes of their rows.
    private static List<string> Told(IReadOnlyList<SchemaModel> modules)
    {
        var database = DatabaseLowering.Lower(modules, NamingConvention.SnakeCase);

        var counted = modules.SelectMany(module =>
            module
                .Entities.Where(x => !x.IsTemplate)
                .SelectMany(entity =>
                    entity
                        .Properties.Where(x => x.IsConcurrency)
                        .Select(x => $"@concurrency {module.ModuleName}.{entity.Name}.{x.Name}")
                )
        );

        return
        [
            .. RepositorySchemas.Statements(database, PostgreSqlRenderer.Instance),
            .. RepositorySchemas.Statements(database, SqliteRenderer.Instance),
            .. counted,
            .. Isolated(modules, database),
        ];
    }
}
