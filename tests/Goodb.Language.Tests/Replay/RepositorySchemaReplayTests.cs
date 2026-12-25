using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Replay;

// For each project of the repository that has schemas, a migration written by hand, in Schemas/, gives the tables of
// its schema.
public sealed class RepositorySchemaReplayTests
{
    public static IEnumerable<string> Projects() => RepositorySchemas.Projects;

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task A_migration_by_hand_gives_the_tables_of_the_schema(string project)
    {
        var state = Replayed.State(Written(project));

        await Assert.That(Difference(project, state.Modules)).IsEqualTo("");
    }

    internal static string Written(string project) =>
        File.ReadAllText(
            Path.Combine(
                RepositorySchemas.Root,
                "tests/Goodb.Language.Tests/Replay/Schemas",
                $"{Path.GetFileName(project)}.goqm"
            )
        );

    /// <summary>What one of the two has and the other has not, one to a line; empty when they are the same.</summary>
    internal static string Difference(string project, IReadOnlyList<SchemaModel> replayed)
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
        ];
    }
}
