using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>What the commands that reach a database do with <c>--history-schema</c> and with an interruption.</summary>
[NotInParallel]
public sealed class DeploymentOptionUseCases
{
    private const string Shop = """
        module shop;

        entity Customer {
          id: Int @primary;
        }
        """;

    // The lock of one migration whose text is 'create module m;' and a line end.
    private static readonly string Locked =
        "goodb-migrations 1 naming=snake_case\n"
        + $"init sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("create module m;\n")))} 1\n";

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task The_history_is_kept_under_the_schema_that_is_named(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.ApplyAsync("--history-schema", "other");

        var there = await run.StatusAsync("--history-schema", "other");
        var elsewhere = await run.StatusAsync();

        await Assert.That(there.Output).Contains("State: UpToDate").Because(there.Transcript);

        await Assert
            .That(elsewhere.Output)
            .Contains("State: Pending")
            .Because(elsewhere.Transcript);
    }

    // 'script' looks at no database, so it says on the console too that no condition was compared.
    [Test]
    public async Task A_script_warns_that_the_condition_of_an_adopted_index_is_not_compared()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.RunAsync("create", "--empty", "--name", "adopted");

        run.Write(
            "0002_adopted.goml",
            "module shop;\nalter entity Customer { adopt @unique(id, where: id > 0, name: \"live\"); }\n"
        );

        await run.RunAsync("lock");

        var script = await run.RunAsync("script", "--provider", ToolDatabase.Sqlite);

        await Assert
            .That(script.Error)
            .Contains("the condition of the adopted index \"live\" is not compared")
            .Because(script.Transcript);
    }

    // A status only reads: a path that is mistyped must not leave a database behind.
    [Test]
    public async Task A_status_of_a_SQLite_file_that_is_not_there_creates_none()
    {
        using var solution = new UserSolution();

        var status = await StatusOfAsync(solution, $"Data Source={solution.PathOf("none.db")}");

        await Assert.That(status.ExitCode).IsEqualTo(0).Because(status.Transcript);
        await Assert.That(status.Output).Contains("State: Pending").Because(status.Transcript);
        await Assert.That(status.Error).Contains("There is no database");
        await Assert.That(File.Exists(solution.PathOf("none.db"))).IsFalse();
    }

    // One that is mistyped would be recorded in a new database, while the real one stays without its record.
    [Test]
    [Arguments("mark 1 --applied", "", "none.db")]
    [Arguments("mark 1 --forget", "", "none.db")]
    [Arguments("baseline", "", "none.db")]
    [Arguments("mark 1 --applied", "file:", "none.db")]
    [Arguments("mark 1 --applied", "", "memory.db")]
    [Arguments("mark 1 --applied", "file:", "memory.db")]
    public async Task A_record_in_a_SQLite_file_that_is_not_there_is_refused_and_creates_none(
        string command,
        string form,
        string file
    )
    {
        using var solution = new UserSolution();

        var recording = await GoodbOverAMigrationAsync(
            solution,
            [.. command.Split(' '), "-c", $"Data Source={form}{solution.PathOf(file)}"]
        );

        await Assert.That(recording.ExitCode).IsEqualTo(1).Because(recording.Transcript);
        await Assert.That(recording.Output).DoesNotContain("Recorded");
        await Assert.That(File.Exists(solution.PathOf(file))).IsFalse();
        await Assert.That(File.Exists(solution.PathOf(file + ".goodb-lock"))).IsFalse();
    }

    // As an empty variable leaves the connection, or one in memory: the record would go with the command.
    [Test]
    [Arguments("")]
    [Arguments(":memory:")]
    [Arguments("m;Mode=Memory;Cache=Shared")]
    [Arguments("file:m?mode=memory")]
    public async Task A_record_in_a_SQLite_database_without_a_file_is_refused(string name)
    {
        using var solution = new UserSolution();

        var recording = await GoodbOverAMigrationAsync(
            solution,
            "mark",
            "1",
            "--applied",
            "-c",
            $"Data Source={name}"
        );

        await Assert.That(recording.ExitCode).IsEqualTo(1).Because(recording.Transcript);
        await Assert.That(recording.Error).Contains("names no");
    }

    // As empty variables leave it. What is opened by such a text would be a default that nobody named.
    [Test]
    [Arguments("apply", ";")]
    [Arguments("apply", "Host=")]
    [Arguments("mark 1 --applied", "Data Source=")]
    [Arguments("baseline", ";")]
    [Arguments("status", ";")]
    [Arguments("status", "Host=")]
    public async Task A_connection_string_without_keys_is_refused(string command, string connection)
    {
        using var solution = new UserSolution();

        var run = await GoodbOverAMigrationAsync(
            solution,
            [.. command.Split(' '), "-c", connection]
        );

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert.That(run.Error).Contains("The connection string names no database.");
    }

    // Which file these name is not known to the tool, so it does not say that there is none.
    [Test]
    [Arguments("file:", "")]
    [Arguments("FILE:", "")]
    [Arguments("file:", "?mode=rwc")]
    [Arguments("|DataDirectory|", "")]
    public async Task A_status_of_a_URI_or_a_data_directory_that_is_not_there_fails_and_creates_none(
        string before,
        string after
    )
    {
        using var solution = new UserSolution();

        var status = await StatusOfAsync(
            solution,
            $"Data Source={before}{solution.PathOf("none.db")}{after}"
        );

        await Assert.That(status.ExitCode).IsEqualTo(1).Because(status.Transcript);
        await Assert.That(status.Error).Contains("unable to open database file");
        await Assert.That(File.Exists(solution.PathOf("none.db"))).IsFalse();
    }

    [Test]
    [Arguments("", "")]
    [Arguments("file:", "")]
    [Arguments("file:", "#part")]
    [Arguments("file:", "?mode=rwc")]
    public async Task A_status_reads_the_SQLite_file_that_the_connection_names(
        string before,
        string after
    )
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.ApplyAsync();
        var file = database.ConnectionString["Data Source=".Length..].Split(';')[0];

        var status = await run.RunAsync("status", "-c", $"Data Source={before}{file}{after}");

        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);
    }

    [Test]
    public async Task A_status_reads_a_SQLite_file_whose_name_has_the_text_of_a_mode()
    {
        using var solution = new UserSolution();
        solution.Write("mode=rwc.db", "");

        var status = await StatusOfAsync(
            solution,
            $"Data Source=file:{solution.PathOf("mode=rwc.db")}?mode=rwc"
        );

        await Assert.That(status.ExitCode).IsEqualTo(0).Because(status.Transcript);
        await Assert.That(status.Error).DoesNotContain("unable to open");
    }

    // A file that is there and cannot be opened is a failure, not a database with nothing applied.
    [Test]
    [Arguments("", "private/app.db")]
    [Arguments("file:", "private/app.db")]
    [Arguments("", "private")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_status_of_a_SQLite_file_that_cannot_be_opened_fails(
        string form,
        string locked
    )
    {
        using var solution = new UserSolution();
        solution.Write("private/app.db", "");
        var mode = File.GetUnixFileMode(solution.PathOf(locked));
        File.SetUnixFileMode(solution.PathOf(locked), UnixFileMode.None);

        try
        {
            var status = await StatusOfAsync(
                solution,
                $"Data Source={form}{solution.PathOf("private/app.db")}"
            );

            await Assert.That(status.ExitCode).IsEqualTo(1).Because(status.Transcript);
            await Assert.That(status.Error).DoesNotContain("There is no database");
        }
        finally
        {
            // The solution could not be deleted with a directory that may not be read.
            File.SetUnixFileMode(solution.PathOf(locked), mode);
        }
    }

    [Test]
    public async Task An_interrupted_apply_ends_with_130()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_shop");
        await run.RunAsync("create", "--empty", "--name", "slow");
        run.Write("0002_slow.goml", "sql { SELECT pg_sleep(120) }\n");
        await run.RunAsync("lock");

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = solution.PathOf("App"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        var arguments = new[]
        {
            Repository.ToolAssembly,
            "migration",
            "apply",
            "--connection",
            database.ConnectionString,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);

        while (
            (
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_stat_activity WHERE state = 'active' "
                        + "AND query LIKE '%pg_sleep(120)%' AND pid <> pg_backend_pid()"
                )
            ).Single() == "0"
        )
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), limit.Token);
        }

        await ProcessRun.RequireAsync(
            "kill",
            solution.Root,
            "-INT",
            process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );

        await process.WaitForExitAsync(limit.Token);

        await Assert.That(process.ExitCode).IsEqualTo(130).Because(await output + await error);
    }

    // The driver gives a statement 30 seconds unless it is told otherwise.
    [Test]
    public async Task A_statement_takes_as_long_as_it_needs()
    {
        var applied = await ApplySleepAsync(seconds: 32, "");

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);
    }

    [Test]
    [Arguments("Command Timeout")]
    [Arguments("CommandTimeout")]
    public async Task A_time_limit_that_the_connection_names_is_kept(string key)
    {
        var refused = await ApplySleepAsync(seconds: 20, $";{key}=1");

        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
        await Assert.That(refused.Error).Contains("ORM251").And.Contains("0001_init");
    }

    private static Task<ProcessRun> StatusOfAsync(UserSolution solution, string connection) =>
        GoodbOverAMigrationAsync(solution, "status", "-c", connection);

    private static async Task<ProcessRun> GoodbOverAMigrationAsync(
        UserSolution solution,
        params string[] arguments
    )
    {
        solution.Write("migrations/0001_init.goml", "create module m;\n");
        solution.Write("migrations/migrations.lock", Locked);

        return await solution.GoodbAsync(".", ["migration", .. arguments]);
    }

    private static async Task<ProcessRun> ApplySleepAsync(int seconds, string options)
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        solution.Write("migrations/0001_init.goml", $"sql {{ SELECT pg_sleep({seconds}) }}\n");
        solution.Write("migrations/migrations.lock", Locked);
        await solution.GoodbAsync(".", ["migration", "lock"]);

        return await solution.GoodbAsync(
            ".",
            ["migration", "apply", "--connection", database.ConnectionString + options]
        );
    }
}
