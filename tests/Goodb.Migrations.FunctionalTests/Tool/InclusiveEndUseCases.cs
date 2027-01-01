namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Issue #412: a table whose periods have their last day in them, with an exclusion that a <c>sql</c> block made, comes to
/// have it in the schema, as <c>postgres::no_overlap</c> with <c>includes_end: true</c> (115).
/// </summary>
public sealed class InclusiveEndUseCases
{
    private const string Rule =
        "postgres::no_overlap(first_day, last_day, per: person, includes_end: true)";

    private const string Leaves = """
        module staff

        postgres::extension btree_gist

        entity Person {
          id: Int @primary
        }

        entity Leave {
          id: Int @primary
          person: Person
          first_day: Date
          last_day: Date

          rules {
            check(first_day <= last_day)
          }
        }
        """;

    private const string ByHand = """
        postgres::sql {
          ALTER TABLE staff.leave ADD CONSTRAINT leave_person_id_first_day_last_day_excl
            EXCLUDE USING gist (person_id WITH =, daterange(first_day, last_day, '[]') WITH &&);
        }
        """;

    [Test]
    public async Task The_exclusion_of_a_block_of_SQL_is_adopted_and_nothing_is_left_to_say()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Leaves, database: "PostgreSql");
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        run.Write("0002_by_hand.goml", ByHand);
        await run.RunAsync("lock");
        await run.ApplyAsync();

        run.Schema(
            Leaves.Replace(
                "check(first_day <= last_day)",
                $"check(first_day <= last_day)\n    {Rule}",
                StringComparison.Ordinal
            )
        );

        await run.RunAsync("create", "--name", "rule");
        run.Edit("0003_rule.goml", $"add {Rule}", $"adopt {Rule}");
        await run.RunAsync("lock");
        await run.ApplyAsync();

        var strict = await run.StatusAsync("--strict", "--check");

        await Assert.That(strict.Output).Contains("State: UpToDate").Because(strict.Transcript);
        await Assert.That(strict.Error.Trim()).IsEmpty();

        await run.RunAsync("create", "--name", "nothing");

        await Assert.That(File.Exists(run.PathOfMigration("0004_nothing.goml"))).IsFalse();
    }
}
