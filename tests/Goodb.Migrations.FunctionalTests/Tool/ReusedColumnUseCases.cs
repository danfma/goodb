using Goodb.Testing.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>A column that passes from one member to another, through the schema the generator records.</summary>
[NotInParallel]
public sealed class ReusedColumnUseCases
{
    private static string Articles(string writer, string editor) =>
        $$"""
            module planner;

            entity Person { id: Int @primary; }

            entity Article {
              id: Int @primary;
              writer: Person @column("{{writer}}");
              editor: Person @column("{{editor}}");
            }
            """;

    private static string Lists(string inbox, string archive) =>
        $$"""
            module planner;

            @table("{{inbox}}")
            entity Inbox { id: Int @primary; title: String; }

            @table("{{archive}}")
            entity Archive { id: Int @primary; title: String; }
            """;

    [Test]
    public async Task Entities_that_exchange_their_tables_are_not_recorded_in_silence()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Lists("first_list", "second_list"));
        await using var database = await PostgresDatabase.CreateAsync();

        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);
        var applied = await solution.GoodbAsync(
            "App",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );
        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        solution.Write("App/schema/app.goql", Lists("second_list", "first_list"));

        var swapped = await solution.GoodbAsync("App", "migration", "create", "--name", "swap");

        await Assert.That(swapped.ExitCode).IsNotEqualTo(0).Because(swapped.Transcript);
        await Assert
            .That(swapped.Error)
            .Contains("held entity 'planner.Inbox' and now holds entity 'planner.Archive'");
        await Assert
            .That(swapped.Error)
            .Contains("held entity 'planner.Archive' and now holds entity 'planner.Inbox'");

        var status = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );
        await Assert.That(status.Output).Contains("State: Drift").Because(status.Transcript);
    }

    [Test]
    public async Task References_that_exchange_their_columns_are_not_recorded_in_silence()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Articles("first_person", "second_person"));
        await using var database = await PostgresDatabase.CreateAsync();

        var first = await solution.GoodbAsync("App", "migration", "create", "--name", "init");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);
        var applied = await solution.GoodbAsync(
            "App",
            "migration",
            "apply",
            "-c",
            database.ConnectionString
        );
        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);

        solution.Write("App/schema/app.goql", Articles("second_person", "first_person"));

        var swapped = await solution.GoodbAsync("App", "migration", "create", "--name", "swap");

        await Assert.That(swapped.ExitCode).IsNotEqualTo(0).Because(swapped.Transcript);

        await Assert
            .That(swapped.Error)
            .Contains("'article.first_person' held member 'writer' and now holds member 'editor'");

        await Assert
            .That(swapped.Error)
            .Contains("'article.second_person' held member 'editor' and now holds member 'writer'");

        var status = await solution.GoodbAsync(
            "App",
            "migration",
            "status",
            "-c",
            database.ConnectionString
        );
        await Assert.That(status.Output).Contains("State: Drift").Because(status.Transcript);
        await Assert.That(status.Output).Contains("member 'editor'");
    }
}
