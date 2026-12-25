using System.Diagnostics;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What <c>goodb migration apply</c> prints.</summary>
public sealed class ToolApplyConformanceTests
{
    private static readonly ColumnSnapshot Id = new("id", "Int", true, true, null);
    private static readonly ColumnSnapshot Code = new("code", "Int", false, false, null);

    [Test]
    public async Task A_refusal_comes_with_the_migrations_applied_before_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members(Id, Code));
        database.Capture(Members(Id));

        var (exitCode, output, error) = await ApplyAsync(database);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("Applied: 0001");
        await Assert.That(error).Contains("Migration 0002");
    }

    [Test]
    public async Task A_failure_comes_with_the_migrations_applied_before_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members(Id));

        var broken = new ConstraintSnapshot(
            ConstraintSnapshotKind.Check,
            "member_missing_check",
            [],
            "\"missing\" > 0"
        );

        database.Capture(new(1, ["app"], [new TableSnapshot("app", "member", [Id], [broken])]));

        var (exitCode, output, error) = await ApplyAsync(database);

        await Assert.That(exitCode).IsNotEqualTo(0);
        await Assert.That(output).Contains("Applied: 0001");
        await Assert.That(error).Contains("Migration 0002 'step' failed");
        await Assert.That(error).Contains("42703");
    }

    // A caller of the library keeps the exception of the database, which says which migration it stopped.
    [Test]
    public async Task A_failure_keeps_its_type_and_tells_the_migration()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members(Id, Code));
        await database.ApplyAsync();
        await database.ExecuteAsync("INSERT INTO app.member (id, code) VALUES (1, 7), (2, 7)");
        var unique = new ConstraintSnapshot(
            ConstraintSnapshotKind.Unique,
            "member_code_key",
            ["code"],
            null
        );
        database.Capture(
            new(1, ["app"], [new TableSnapshot("app", "member", [Id, Code], [unique])])
        );

        var failure = await Assert
            .That(async () => await database.ApplyAsync())
            .Throws<PostgresException>();

        await Assert.That(failure!.SqlState).IsEqualTo("23505");
        await Assert
            .That(failure.Data[MigrationRunner.FailedMigrationKey])
            .IsEqualTo("0002 'step'");
    }

    private static SchemaSnapshot Members(params ColumnSnapshot[] columns) =>
        new(1, ["app"], [new TableSnapshot("app", "member", columns, [])]);

    private static async Task<(int ExitCode, string Output, string Error)> ApplyAsync(
        MigratedDatabase database
    )
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList =
            {
                Path.Combine(AppContext.BaseDirectory, "Goodb.Tool.dll"),
                "migration",
                "apply",
                "--migrations-dir",
                database.MigrationsDirectory,
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["GOODB_DB"] = database.ConnectionString },
        };

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, await output, await error);
    }
}
