using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;

namespace Goodb.Migrations.Tests.Authoring;

public class CreateOverRandomSchemaTests
{
    private const int Chains = 3000;
    private const int Steps = 5;

    [Test]
    public async Task Each_migration_between_random_schemas_replays_and_leaves_only_what_it_says()
    {
        var problems = new List<string>();
        var pairs = 0;

        for (var seed = 0; seed < Chains && problems.Count < 5; seed++)
        {
            pairs += Run(seed, problems);
        }

        await Assert.That(problems.Count).IsEqualTo(0).Because(string.Join("\n\n", problems));
        await Assert.That(pairs).IsGreaterThan(3000);
    }

    // A schema with an error is passed over, so one that writes a form the language removed would go unnoticed, with
    // whatever it was drawn to show.
    [Test]
    public async Task A_random_schema_writes_no_removed_form()
    {
        var removed = Enumerable
            .Range(0, Chains)
            .Select(x => CreateRounds.Read(RandomSchema.Start(new Random(x)).Files()))
            .SelectMany(x => x.Diagnostics)
            .Where(x => x.Descriptor.Id == "ORM105")
            .Select(x => x.Message)
            .Take(3);

        await Assert.That(removed).IsEmpty();
    }

    // One project through several schemas, some of them ones it had before; the number of pairs it was held to.
    private static int Run(int seed, List<string> problems)
    {
        var random = new Random(seed);
        var rounds = new CreateRounds();
        var history = new List<RandomSchema>();
        var schema = RandomSchema.Start(random);
        var pairs = 0;

        for (var step = 0; step < Steps; step++)
        {
            var project = CreateRounds.Read(schema.Files());

            if (!project.HasErrors && schema.Entities.Count > 0)
            {
                var problem = ProblemOf(rounds, project);

                if (problem is not null)
                {
                    problems.Add(
                        $"seed {seed} step {step}: {problem}\n--- schema\n"
                            + string.Join("", schema.Files().Select(x => x.Text))
                            + "--- migrations\n"
                            + string.Join("---\n", rounds.Migrations)
                    );

                    return pairs;
                }

                history.Add(schema);
                pairs++;
            }

            schema = Next(random, history, schema);
        }

        return pairs;
    }

    private static RandomSchema Next(Random random, List<RandomSchema> history, RandomSchema schema)
    {
        var next =
            history.Count > 1 && random.Next(4) == 0 ? history[random.Next(history.Count)] : schema;

        for (var i = 0; i <= random.Next(4); i++)
        {
            next = next.Changed(random);
        }

        return next;
    }

    private static string? ProblemOf(CreateRounds rounds, DeclaredSchema project)
    {
        try
        {
            return rounds.Create(project);
        }
        catch (Exception exception)
        {
            return exception.ToString();
        }
    }
}
