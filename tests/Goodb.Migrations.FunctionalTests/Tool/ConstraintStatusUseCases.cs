namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Issue #68: CLI end-to-end tests for <c>status</c>, <c>status --check</c>, <c>status --strict</c>, <c>apply</c>,
/// and <c>baseline</c> on PostgreSQL and SQLite when constraints are missing or <c>NOT VALID</c>.
/// </summary>
public sealed class ConstraintStatusUseCases
{
    private const string Booking = """
        module app

        entity Room {
          id: Int @primary
          name: String
        }

        entity Booking {
          id: Int @primary
          room: Room
          day: String
          kind: String @one_of("standard", "vip")

          rules {
            unique(room, day)
          }
        }
        """;

    [Test]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_day_key",
        "booking_room_id_day_key"
    )]
    [Arguments("ALTER TABLE app.booking DROP CONSTRAINT booking_kind_oneof", "booking_kind_oneof")]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_fkey",
        "booking_room_id_fkey"
    )]
    public async Task PostgreSql_cli_status_check_strict_and_apply_report_missing_constraint(
        string dropSql,
        string constraint
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Booking);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync(dropSql);

        var status = await run.GoodbAsync(
            "status",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        var check = await run.GoodbAsync(
            "status",
            "--check",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        var strict = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        foreach (var result in new[] { status, check, strict })
        {
            await Assert.That(result.ExitCode).IsEqualTo(1).Because(result.Transcript);
            await Assert.That(result.Output).Contains("State: Diverged");
            await Assert.That(result.Error).Contains("ORM645").And.Contains(constraint);
        }

        var apply = await run.GoodbAsync("apply", "--connection", database.ConnectionString);

        await Assert.That(apply.ExitCode).IsEqualTo(0).Because(apply.Transcript);
        await Assert.That(apply.Error).Contains("warning:").And.Contains(constraint);
    }

    // Issue #430: the statement of the message is run as it is given.
    [Test]
    public async Task PostgreSql_cli_status_strict_is_in_order_after_the_statement_that_takes_the_unique_index()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Booking);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_day_key;
            CREATE UNIQUE INDEX booking_room_id_day_key ON app.booking (room_id, day);
            """
        );

        var strict = new[]
        {
            "status",
            "--check",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString,
        };

        var before = await run.GoodbAsync(strict);

        await Assert.That(before.ExitCode).IsEqualTo(1).Because(before.Transcript);
        await Assert.That(before.Error).Contains("ORM645").And.Contains("UNIQUE USING INDEX");

        var statement = before.Error[
            (before.Error.IndexOf("Run: ", StringComparison.Ordinal) + "Run: ".Length)..
        ];

        await database.ExecuteAsync(statement[..(statement.IndexOf(';') + 1)]);

        var after = await run.GoodbAsync(strict);

        await Assert.That(after.ExitCode).IsEqualTo(0).Because(after.Transcript);
    }

    [Test]
    public async Task PostgreSql_cli_status_warns_on_NOT_VALID_and_strict_fails()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Booking);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");
        await run.ApplyAsync();

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_kind_oneof;
            ALTER TABLE app.booking ADD CONSTRAINT booking_kind_oneof
              CHECK (kind IN ('standard', 'vip')) NOT VALID;
            """
        );

        var relaxed = await run.GoodbAsync(
            "status",
            "--check",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        var strict = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(relaxed.ExitCode).IsEqualTo(0).Because(relaxed.Transcript);
        await Assert.That(relaxed.Output).Contains("State: UpToDate");

        await Assert
            .That(relaxed.Error)
            .Contains("warning:")
            .And.Contains("NOT VALID")
            .And.Contains("VALIDATE CONSTRAINT");

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Error).Contains("--strict");
    }

    [Test]
    public async Task Sqlite_cli_baseline_status_check_strict_and_apply_report_missing_constraints()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Booking);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);

        await run.RunAsync("create", "--name", "init");

        await database.ExecuteAsync(
            """
            CREATE TABLE "app.room" (id INTEGER NOT NULL PRIMARY KEY, name TEXT NOT NULL);
            CREATE TABLE "app.booking" (
              id INTEGER NOT NULL PRIMARY KEY,
              day TEXT NOT NULL,
              kind TEXT NOT NULL,
              room_id INTEGER NOT NULL
            );
            """
        );

        var baseline = await run.GoodbAsync("baseline", "--connection", database.ConnectionString);

        await Assert.That(baseline.ExitCode).IsEqualTo(0).Because(baseline.Transcript);

        await Assert
            .That(baseline.Output)
            .Contains("booking_room_id_day_key")
            .And.Contains("booking_kind_oneof")
            .And.Contains("booking_room_id_fkey");

        var strict = await run.GoodbAsync(
            "status",
            "--check",
            "--strict",
            "--no-build",
            "--connection",
            database.ConnectionString
        );

        await Assert.That(strict.ExitCode).IsEqualTo(1).Because(strict.Transcript);
        await Assert.That(strict.Output).Contains("State: Diverged");

        await Assert
            .That(strict.Error)
            .Contains("ORM645")
            .And.Contains("booking_room_id_day_key")
            .And.Contains("booking_kind_oneof")
            .And.Contains("booking_room_id_fkey");

        var apply = await run.GoodbAsync("apply", "--connection", database.ConnectionString);

        await Assert.That(apply.ExitCode).IsEqualTo(0).Because(apply.Transcript);

        await Assert
            .That(apply.Error)
            .Contains("warning:")
            .And.Contains("booking_room_id_day_key")
            .And.Contains("booking_kind_oneof")
            .And.Contains("booking_room_id_fkey");
    }
}
