using System;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>What the message of a cancelled migration says that it cites.</summary>
public sealed class MigrationCanceledTests
{
    private const string Text =
        "without transaction\n"
        + "sql { SELECT 'goodb migration apply' }\n"
        + "sql { SELECT 'goodb migration status' }\n";

    [Test]
    public async Task The_statements_that_ran_and_that_was_running_are_cited_as_the_message_has_them()
    {
        var migration = Prepared();
        var ran = migration.Statements[0];
        var running = migration.Statements[1];

        var cancelled = new MigrationCanceledException(
            migration,
            [ran],
            running,
            new OperationCanceledException()
        );

        await Assert
            .That(string.Join('|', cancelled.Cited))
            .IsEqualTo($"{ran.Terminated}|{running.Terminated}");

        await Assert.That(cancelled.Message).Contains(ran.Terminated);
        await Assert.That(cancelled.Message).Contains(running.Terminated);
    }

    private static PreparedMigration Prepared()
    {
        var reading = ReadableDirectory.From([
            new MigrationDirectoryFile("migrations/0001_m1.goml", Text),
            new MigrationDirectoryFile(
                "migrations/migrations.lock",
                $"goodb-migrations 1 naming=snake_case\nm1 {MigrationHash.Of(Text).Value} 1\n"
            ),
        ]);

        return PreparedDirectory
            .Of(reading.Directory!, SqliteMigrationDatabase.Instance)
            .InFileOrder.Migrations[0];
    }
}
