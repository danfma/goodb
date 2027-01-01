using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// The planner of <c>create</c>, which <c>status</c> asks, compares declarations. The outline that the order of a database
/// is held to compares tables. What the tables differ in, <c>create</c> has to write: the other way round is not so, for a
/// declaration may say anew what the tables have, such as the name that a table already has.
/// </summary>
public class SchemaEqualityTests
{
    private const int Chains = 3000;
    private const int Steps = 5;
    private const int ProblemsShown = 5;

    [Test]
    public async Task No_tables_differ_without_a_migration_from_each_schema_of_the_repository_to_each_other()
    {
        var schemas = CreateOverRepositoryTests
            .Projects()
            .Select(x => (Name: x, Schema: Read(x)))
            .ToList();

        var problems = new List<string>();

        foreach (var from in schemas)
        {
            var rounds = new CreateRounds();
            rounds.Create(from.Schema);

            problems.AddRange(
                schemas
                    .Select(to =>
                        Disagreement(rounds.State, to.Schema) is { } said
                            ? $"{from.Name} to {to.Name}: {said}"
                            : null
                    )
                    .OfType<string>()
            );
        }

        await Assert.That(schemas.Count).IsGreaterThan(3);
        await Assert.That(problems.Count).IsEqualTo(0).Because(Shown(problems));
    }

    [Test]
    public async Task No_tables_differ_without_a_migration_over_random_schemas()
    {
        var problems = new List<string>();
        var compared = 0;

        for (var seed = 0; seed < Chains && problems.Count < ProblemsShown; seed++)
        {
            compared += Run(seed, problems);
        }

        await Assert.That(problems.Count).IsEqualTo(0).Because(Shown(problems));
        await Assert.That(compared).IsGreaterThan(Chains * 2);
    }

    private static int Run(int seed, List<string> problems)
    {
        var random = new Random(seed);
        var rounds = new CreateRounds();
        var schema = RandomSchema.Start(random);
        var compared = 0;

        for (var step = 0; step < Steps; step++)
        {
            var project = CreateRounds.Read(schema.Files());

            if (!project.HasErrors && schema.Entities.Count > 0)
            {
                // Before the migration to it, when they are apart, and after, when they are mostly one.
                var before = Disagreement(rounds.State, project);
                rounds.Create(project);
                var after = Disagreement(rounds.State, project);
                compared += 2;

                if ((before ?? after) is { } said)
                {
                    problems.Add(
                        $"seed {seed} step {step}: {said}\n--- schema\n"
                            + string.Join("", schema.Files().Select(x => x.Text))
                            + "--- migrations\n"
                            + string.Join("---\n", rounds.Migrations)
                    );

                    return compared;
                }
            }

            for (var i = 0; i <= random.Next(4); i++)
            {
                schema = schema.Changed(random);
            }
        }

        return compared;
    }

    private static string? Disagreement(SchemaState state, DeclaredSchema project)
    {
        const NamingConvention Convention = NamingConvention.SnakeCase;

        var plan = MigrationPlanner.Plan(
            state,
            SchemaShape.Of(project.Modules, Convention),
            Convention,
            []
        );

        var identities = project
            .Modules.SelectMany(module =>
                module.Entities.Select(entity => (module.ModuleName, EntityName: entity.Name))
            )
            .Select((x, i) => new EntityIdentity(x.ModuleName, x.EntityName, i))
            .ToList();

        // What a reference of another module reaches is known once the files are linked.
        var meant = new SchemaState(
            [.. SchemaLinker.Link(project.Modules, Convention).Select(WithTheirColumns)],
            [],
            [],
            [],
            identities
        );
        var given = state with { Columns = [], Entities = [], KeptModules = [] };

        var differences = SchemaOutline.Differences(
            SchemaOutline.Of(meant, Convention, PostgreSqlTranslation.Instance),
            SchemaOutline.Of(given, Convention, PostgreSqlTranslation.Instance)
        );

        return plan.Text.Length > 0 || differences.Count == 0
            ? null
            : $"create writes nothing, and the outline says:\n{string.Join('\n', differences)}";
    }

    // As a replay has them: a computed member that the table keeps (116) is a member with a column.
    private static SchemaModel WithTheirColumns(SchemaModel module) =>
        module with
        {
            Entities = new EquatableArray<EntityModel>([
                .. module.Entities.Select(x => x.WithKeptColumns()),
            ]),
        };

    private static string Shown(List<string> problems) =>
        string.Join("\n\n", problems.Take(ProblemsShown));

    private static DeclaredSchema Read(string project) =>
        CreateRounds.Read(
            RepositorySchemas
                .FilesOf(project)
                .Select(x => (x, File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))))
        );
}
