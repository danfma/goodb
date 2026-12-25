using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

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

        await Assert.That(SchemaTables.Difference(project, state.Modules)).IsEqualTo("");
    }

    internal static string Written(string project) =>
        File.ReadAllText(
            Path.Combine(
                RepositorySchemas.Root,
                "tests/Goodb.Language.Tests/Replay/Schemas",
                $"{Path.GetFileName(project)}.goqm"
            )
        );
}
