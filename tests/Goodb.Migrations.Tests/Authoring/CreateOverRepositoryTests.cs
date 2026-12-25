using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Providers.ConformanceTests;

namespace Goodb.Migrations.Tests.Authoring;

public class CreateOverRepositoryTests
{
    // The fixtures of the grammar and of the errors are not schemas that a project could compile.
    public static IEnumerable<string> Projects() =>
        RepositorySchemas.Projects.Where(x => !Read(x).HasErrors);

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task The_first_migration_of_a_schema_of_the_repository_leaves_nothing(
        string project
    )
    {
        var rounds = new CreateRounds();

        await Assert.That(rounds.Create(Read(project))).IsNull();
        await Assert.That(rounds.Create(Read(project))).IsNull();
        await Assert.That(rounds.Migrations.Count).IsLessThanOrEqualTo(1);
    }

    [Test]
    public async Task A_migration_from_each_schema_of_the_repository_to_each_other_replays()
    {
        var schemas = Projects().Select(x => (Name: x, Schema: Read(x))).ToList();

        var problems = schemas
            .SelectMany(_ => schemas, (from, to) => (From: from, To: to))
            .Where(x => x.From.Name != x.To.Name)
            .Select(x =>
            {
                var rounds = new CreateRounds();
                var problem = rounds.Create(x.From.Schema) ?? rounds.Create(x.To.Schema);

                return problem is null
                    ? null
                    : $"{x.From.Name} to {x.To.Name}: {problem}\n{rounds.Migrations[rounds.Migrations.Count - 1]}";
            })
            .Where(x => x is not null)
            .ToList();

        await Assert.That(schemas.Count).IsGreaterThan(3);
        await Assert.That(problems.Count).IsEqualTo(0).Because(problems.FirstOrDefault() ?? "");
    }

    private static DeclaredSchema Read(string project) =>
        CreateRounds.Read(
            RepositorySchemas
                .FilesOf(project)
                .Select(x => (x, File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))))
        );
}
