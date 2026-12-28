using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Files;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Tests.Authoring;

public class CreateOverRepositoryTests
{
    private const string HandWritten = "tests/Goodb.Language.Tests/Replay/Schemas";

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

    // The migrations written by hand for the tables of each project (specs/031, "Repository schemas").
    public static IEnumerable<string> ByHand() =>
        Directory
            .EnumerateFiles(Path.Combine(RepositorySchemas.Root, HandWritten), "*.goml")
            .Select(x => Path.GetFileNameWithoutExtension(x))
            .Order(System.StringComparer.Ordinal);

    [Test]
    public async Task Each_project_of_the_repository_has_a_migration_written_by_hand()
    {
        await Assert
            .That(ByHand())
            .IsEquivalentTo(RepositorySchemas.Projects.Select(x => Path.GetFileName(x)));
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Create_over_the_migration_written_by_hand_writes_nothing(string project)
    {
        var rounds = new CreateRounds(Written(Path.GetFileName(project)));

        await Assert.That(rounds.Create(Read(project))).IsNull();
        await Assert.That(string.Join("\n", rounds.Migrations.Skip(1))).IsEqualTo("");
    }

    [Test]
    [MethodDataSource(nameof(ByHand))]
    public async Task A_migration_from_each_file_written_by_hand_to_each_schema_replays(string name)
    {
        var problems = Projects()
            .Select(x =>
            {
                var rounds = new CreateRounds(Written(name));
                var problem = rounds.Create(Read(x));

                return problem is null
                    ? null
                    : $"{name} to {x}: {problem}\n{rounds.Migrations[rounds.Migrations.Count - 1]}";
            })
            .Where(x => x is not null)
            .ToList();

        await Assert.That(problems.Count).IsEqualTo(0).Because(problems.FirstOrDefault() ?? "");
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Existing_migrations_replay_to_the_same_lock_for_PostgreSQL_alone(
        string project
    )
    {
        var sources = RepositorySchemas
            .FilesOf(project)
            .Select(x => new SchemaSource(
                x,
                File.ReadAllText(Path.Combine(RepositorySchemas.Root, x)),
                "snake_case"
            ))
            .ToList();

        var initial = MigrationProposal.Of([], new MigrationRequest(sources, "init"));

        await Assert.That(initial.Diagnostics.Where(x => x.IsError)).IsEmpty();

        if (initial.File is null)
        {
            return;
        }

        var directory = new MigrationDirectoryFile[]
        {
            new(initial.File.FileName.FileName, initial.File.Text),
            new(MigrationLock.FileName, initial.File.LockText),
        };

        var postgresOnly = MigrationProposal.Of(
            [],
            new MigrationRequest(sources, "init") { Target = TargetDatabase.PostgreSql }
        );

        var replayed = ReplayedDirectory.Read(
            directory,
            NamingConvention.SnakeCase,
            TargetDatabase.PostgreSql
        );

        var next = MigrationProposal.Of(
            directory,
            new MigrationRequest(sources, "next") { Target = TargetDatabase.PostgreSql }
        );

        await Assert.That(postgresOnly.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(postgresOnly.File).IsNotNull();
        await Assert.That(postgresOnly.File!.Text).IsEqualTo(initial.File.Text);
        await Assert.That(postgresOnly.File.LockText).IsEqualTo(initial.File.LockText);
        await Assert.That(replayed.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(next.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(next.File).IsNull();
    }

    private static string Written(string name) =>
        File.ReadAllText(Path.Combine(RepositorySchemas.Root, HandWritten, $"{name}.goml"));

    private static DeclaredSchema Read(string project) =>
        CreateRounds.Read(
            RepositorySchemas
                .FilesOf(project)
                .Select(x => (x, File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))))
        );
}
