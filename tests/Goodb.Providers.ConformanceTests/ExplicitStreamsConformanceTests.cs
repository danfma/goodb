using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Streams;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Real-database conformance for spec 081: explicit streams and counting inserts.</summary>
public sealed class ExplicitStreamsConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task List_and_stream_give_the_same_rows_and_empty_gives_empty_list(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var empty = await session.ListBooks();

        await Assert.That(empty).IsNotNull();
        await Assert.That(empty).IsEmpty();

        await session.AddBookCount(1, "b1", new Label("One"), 10);
        await session.AddBookCount(2, "b2", new Label("Two"), 20);
        await session.AddBookCount(3, "b3", new Label("Three"), 30);

        var asList = await session.ListBooks();
        var stream = session.StreamBooks();
        var firstPass = new List<StreamBook>();

        await foreach (var book in stream)
        {
            firstPass.Add(book);
        }

        await Assert.That(asList.Select(x => x.Code)).IsEquivalentTo(["b1", "b2", "b3"]);
        await Assert.That(firstPass).IsEquivalentTo(asList);

        // Enumerating the stream again sends the query again and sees rows written meanwhile.
        await session.AddBookCount(4, "b4", new Label("Four"), 40);
        var secondPass = new List<StreamBook>();

        await foreach (var book in stream)
        {
            secondPass.Add(book);
        }

        await Assert.That(secondPass.Select(x => x.Code)).IsEquivalentTo(["b1", "b2", "b3", "b4"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task List_lets_the_next_command_of_the_transaction_run(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBookCount(1, "b1", new Label("One"), 10);
        await session.AddBookCount(2, "b2", new Label("Two"), 20);

        await using var transaction = await session.BeginTransactionAsync();
        var books = await session.ListBooks();

        foreach (var book in books)
        {
            var updated = await session.BumpBookPrice(book.Id, 5);
            await Assert.That(updated).IsEqualTo(1);
        }

        await transaction.CommitAsync();

        var after = await session.ListBooks();

        await Assert.That(after.Select(x => x.Price)).IsEquivalentTo([15, 25]);
    }

    [Test]
    public async Task An_open_stream_blocks_the_next_command_of_the_transaction_on_PostgreSql()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBookCount(1, "b1", new Label("One"), 10);
        await session.AddBookCount(2, "b2", new Label("Two"), 20);

        await using var transaction = await session.BeginTransactionAsync();
        await using var enumerator = session.StreamBooks().GetAsyncEnumerator();

        await Assert.That(await enumerator.MoveNextAsync()).IsTrue();

        await Assert
            .That(async () => await session.BumpBookPrice(enumerator.Current.Id, 5))
            .Throws<NpgsqlOperationInProgressException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Failure_at_the_third_row_fails_the_list_call_and_forbids_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBookCount(1, "b1", new Label("ok-1"), 10);
        await session.AddBookCount(2, "b2", new Label("ok-2"), 20);
        await session.AddBookCount(3, "b3", new Label("unreadable-3"), 30);

        await using var transaction = await session.BeginTransactionAsync();

        await Assert.That(async () => await session.ListBooks()).Throws<FormatException>();

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task List_query_honors_cancellation_before_and_during_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var cancelTag = "cancel-" + Guid.NewGuid().ToString("N");
        await session.AddBookCount(1, "b1", new Label("ok-1"), 10);
        await session.AddBookCount(2, "b2", new Label(cancelTag), 20);
        await session.AddBookCount(3, "b3", new Label("ok-3"), 30);

        using var preCancelled = new CancellationTokenSource();
        await preCancelled.CancelAsync();

        await Assert
            .That(async () => await session.ListBooks(preCancelled.Token))
            .Throws<OperationCanceledException>();

        using var midRead = new CancellationTokenSource();
        LabelConverter.OnRead[cancelTag] = midRead.Cancel;

        try
        {
            await Assert
                .That(async () => await session.ListBooks(midRead.Token))
                .Throws<OperationCanceledException>();
        }
        finally
        {
            LabelConverter.OnRead.TryRemove(cancelTag, out _);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Log_records_list_query_rows_and_failure_at_third_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();

        await session.AddBookCount(1, "b1", new Label("ok-1"), 10);
        await session.AddBookCount(2, "b2", new Label("ok-2"), 20);
        log.Clear();

        var books = await session.ListBooks();

        await Assert.That(books.Count).IsEqualTo(2);

        var executed = log.Entries.Single(x => x.Event.Id == SqlLogEvents.StatementExecuted);
        await Assert.That(executed.Message).Contains("Rows: 2.");

        await session.AddBookCount(3, "b3", new Label("unreadable-3"), 30);
        log.Clear();

        await Assert.That(async () => await session.ListBooks()).Throws<FormatException>();

        var failed = log.Entries.Single(x => x.Event.Id == SqlLogEvents.StatementFailed);
        await Assert.That(failed.Message).Contains("Rows: 2.");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Plain_inserts_without_returning_count_written_rows_and_with_keeps_key(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var plain = await session.AddBookCount(1, "b1", new Label("One"), 10);
        await Assert.That(plain).IsEqualTo(1);

        var discardedNew = await session.DiscardBookCount(2, "b2", new Label("Two"), 20);
        var discardedConflict = await session.DiscardBookCount(99, "b2", new Label("TwoAgain"), 25);
        await Assert.That((discardedNew, discardedConflict)).IsEqualTo((1, 0));

        var upsertedNew = await session.UpsertBookCount(3, "b3", new Label("Three"), 30);
        var upsertedConflict = await session.UpsertBookCount(99, "b3", new Label("ThreeV2"), 35);
        await Assert.That((upsertedNew, upsertedConflict)).IsEqualTo((1, 1));

        var conditionalNew = await session.UpdateIfBookCount(4, "b4", new Label("Four"), 40);
        var conditionalRejected = await session.UpdateIfBookCount(99, "b4", new Label("Lower"), 20);

        var conditionalAccepted = await session.UpdateIfBookCount(
            99,
            "b4",
            new Label("Higher"),
            50
        );

        await Assert
            .That((conditionalNew, conditionalRejected, conditionalAccepted))
            .IsEqualTo((1, 0, 1));

        var generatedCount = await session.AddTicketCount("counted");
        var generatedId = await session.AddTicketId("returned");
        await Assert.That(generatedCount).IsEqualTo(1);
        await Assert.That(generatedId).IsGreaterThan(1);

        var paired = await session.AddAuthorAndPost("Ada", 10, "Hello");
        await Assert.That(paired).IsEqualTo(1);

        var posts = await session.ListPosts();
        await Assert.That(posts.Count).IsEqualTo(1);
        await Assert.That(posts[0].Title).IsEqualTo("Hello");
        await Assert.That(posts[0].Author.Id).IsGreaterThan(0);
    }

    [Test]
    public async Task Plain_insert_without_returning_succeeds_without_SELECT_right_or_policy_on_PostgreSql()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var role = "insert_only_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA streams TO "{role}";
            GRANT INSERT ON streams.blind_drop TO "{role}";
            """
        );

        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(builder.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        // No RETURNING: needs neither SELECT privilege nor a passing SELECT policy.
        var written = await session.DropBlind(1, "secret-drop");
        await Assert.That(written).IsEqualTo(1);

        // With RETURNING: PostgreSQL requires SELECT privilege and refuses the role.
        await Assert
            .That(async () => await session.DropBlindReturning(2, "blocked"))
            .Throws<PostgresException>();

        // Even with SELECT privilege granted, a restrictive SELECT policy hides the new row from RETURNING,
        // while a plain insert without RETURNING does not trigger the SELECT policy at all.
        await harness.ExecuteAsync(
            $"""
            GRANT SELECT ON streams.blind_drop TO "{role}";
            ALTER TABLE streams.blind_drop ENABLE ROW LEVEL SECURITY;
            CREATE POLICY blind_allow_insert ON streams.blind_drop FOR INSERT TO "{role}" WITH CHECK (true);
            CREATE POLICY blind_deny_select ON streams.blind_drop FOR SELECT TO "{role}" USING (false);
            """
        );

        var writtenAgain = await session.DropBlind(3, "still-works");
        await Assert.That(writtenAgain).IsEqualTo(1);

        await Assert
            .That(async () => await session.DropBlindReturning(4, "hidden-by-policy"))
            .Throws<PostgresException>();
    }
}
