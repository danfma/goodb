using System;
using System.Data.Common;
using System.Threading.Tasks;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A session of PostgreSQL whose connection the server has ended.</summary>
public sealed class FallenConnectionConformanceTests
{
    // Rolling back after the failure of a statement is what every caller does, so it must not take its place.
    [Test]
    public async Task A_rollback_after_the_failure_that_ended_the_connection_says_nothing()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await EndAsync(database, session);

        await Assert
            .That(async () =>
                await session.ExecuteAsync(new AdmittedStatement(new PreparedStatement("SELECT 1")))
            )
            .Throws<DbException>();

        await session.RollbackAsync();
    }

    // Nothing has failed before it, so the rollback is who has to say it.
    [Test]
    public async Task A_rollback_that_is_first_to_meet_the_ended_connection_says_so()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await EndAsync(database, session);

        await Assert.That(async () => await session.RollbackAsync()).Throws<DbException>();
    }

    // Returning would say that the row was kept.
    [Test]
    public async Task A_commit_after_the_failure_that_ended_the_connection_says_that_nothing_was_committed()
    {
        await using var database = await CreateAsync();
        await database.ExecuteAsync("CREATE TABLE kept (id integer)");
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();

        await session.ExecuteAsync(
            new AdmittedStatement(new PreparedStatement("INSERT INTO kept VALUES (1)"))
        );

        await EndAsync(database, session);

        await Assert
            .That(async () =>
                await session.ExecuteAsync(new AdmittedStatement(new PreparedStatement("SELECT 1")))
            )
            .Throws<DbException>();

        var failure = await Assert
            .That(async () => await session.CommitAsync())
            .Throws<LostTransactionException>();

        await Assert.That(failure!.IsTransient).IsTrue();
        await Assert.That(new PostgreSqlStatementExecution().IsUnanswered(failure)).IsFalse();
        await Assert.That(await database.RowsAsync("SELECT id FROM kept")).IsEmpty();

        // Asked again, it says the same, until a rollback ends the transaction.
        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<LostTransactionException>();

        await session.RollbackAsync();
    }

    // Disposed with the transaction that the refused commit kept.
    [Test]
    public async Task A_session_whose_commit_was_not_sent_is_disposed_without_an_error()
    {
        await using var database = await CreateAsync();
        var session = await new FallingBeforeCommitDataSource(database, EndAsync).OpenAsync();
        await session.BeginAsync();
        await session.ExecuteAsync(new AdmittedStatement(new PreparedStatement("SELECT 1")));

        await Assert
            .That(async () => await session.CommitAsync())
            .Throws<LostTransactionException>();

        await session.DisposeAsync();
    }

    // Through the session of the application, whose transaction has ended although that of the port is kept.
    [Test]
    public async Task A_transaction_of_the_application_says_that_nothing_was_committed()
    {
        await using var database = await CreateAsync();
        var dataSource = new FallingBeforeCommitDataSource(database, EndAsync);
        await using var factory = new SessionFactory(dataSource);
        await using var session = await factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await session.ExecuteWriteAsync(new PreparedStatement("SELECT 1"));

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<LostTransactionException>();

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();
    }

    // The COMMIT is sent here, so that nobody answers it says nothing of what became of it.
    [Test]
    public async Task A_commit_that_is_first_to_meet_the_ended_connection_stays_unanswered()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        await session.BeginAsync();
        await EndAsync(database, session);

        var failure = await Assert
            .That(async () => await session.CommitAsync())
            .Throws<DbException>();

        await Assert.That(new PostgreSqlStatementExecution().IsUnanswered(failure!)).IsTrue();
    }

    // The run asks the history only about a commit that may have been done, and this one was never sent.
    [Test]
    public async Task A_migration_whose_connection_fell_before_its_commit_is_refused_as_not_committed()
    {
        await using var database = await CreateAsync();

        var applier = new MigrationApplier(
            new FallingBeforeCommitDataSource(database, EndAsync),
            ToolVersion
        );

        var report = await applier.ApplyAsync(
            HandMadeMigrations.Of([Initial()]),
            allowDestructive: false
        );

        await Assert.That(report.Applied).IsEmpty();

        // A commit that was not answered is refused in other words, after the history was asked.
        await Assert
            .That(report.Refusal!.Message)
            .Contains("It failed with 40000: The transaction was lost with its connection");

        await Assert
            .That(await database.RowsAsync("SELECT to_regnamespace('app') IS NULL"))
            .IsEquivalentTo(["True"]);
    }

    private static async Task EndAsync(AppliedDatabase database, IDbSession session)
    {
        var process = 0;

        await foreach (
            var id in session.QueryAsync(
                new AdmittedStatement(new PreparedStatement("SELECT pg_backend_pid()")),
                static x => x.GetValue<int>(0)
            )
        )
        {
            process = id;
        }

        // It waits until the process is gone.
        await database.ExecuteAsync($"SELECT pg_terminate_backend({process}, 10000)");
    }
}
