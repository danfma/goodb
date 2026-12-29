using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Goodb.Providers.ConformanceTests.Schema.ColumnTypes;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Items;
using Goodb.Providers.ConformanceTests.Schema.Queue;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence;
using Goodb.UserTypes.Persistence.Helpdesk;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using Account = Goodb.Providers.ConformanceTests.Schema.ColumnTypes.Account;
using Pupil = Goodb.Providers.ConformanceTests.Schema.Isolation.Pupil;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A session over a connection of the application (051) with the features that came after it was written.</summary>
public sealed class ExistingConnectionFeaturesConformanceTests
{
    // A session over a connection holds no session values (041): a policed table is refused before anything is sent.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_table_with_a_policy_is_refused_and_the_transaction_goes_on(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var log = new RecordedLog();
        await caller.BeginAsync();
        await caller.NoteAsync("before");

        if (provider == "postgres")
        {
            // Nor do the settings of the application stand in for the values of a session.
            await caller.ExecuteAsync(
                "SELECT set_config('goodb.tenant_id', '11111111-1111-1111-1111-111111111111', true)"
            );
        }

        await using var session = caller.Session(log);

        var refusals = new[]
        {
            await RefusalOf(async () => await session.GetAsync(new Schema.Isolation.PupilKey(1))),
            await RefusalOf(async () => await session.IsolatedPupils().ToListAsync()),
            await RefusalOf(async () => await session.IsolatedAddPupil(1, "planted", 0)),
            await RefusalOf(async () => await session.IsolatedWho()),
        };

        foreach (var refusal in refusals)
        {
            await Assert.That(refusal).Contains("a session over your own connection holds no");
        }

        await Assert.That(log.Entries).IsEmpty();
        await caller.NoteAsync("after");
        await caller.CommitAsync();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", true)]
    [Arguments("sqlite", false)]
    public async Task Types_of_the_application_are_converted_in_and_out(
        string provider,
        bool commits
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var ada = MemberId.From(Guid.NewGuid());
        var mail = Email.From("ada@example.org");
        var boss = MemberId.From(Guid.NewGuid());
        var seen = Visit.From(new DateTime(2026, 3, 1, 10, 30, 0, DateTimeKind.Utc));
        await caller.BeginAsync();
        await using var session = caller.Session();

        await using (var unit = await session.JoinOrBeginTransactionAsync())
        {
            await session.AddPlainMember(boss, Email.From("boss@example.org"));
            await session.AddMember(ada, mail, Priority.From(5), seen, boss);
            await unit.CommitAsync();
        }

        var read = (await session.MemberByEmail(mail).ToListAsync()).Single();
        var listed = await session.MembersIn([mail], [Priority.From(5)]).ToListAsync();

        await Assert.That(read.Id).IsEqualTo(ada);
        await Assert.That(read.Priority).IsEqualTo(Priority.From(5));
        await Assert.That(read.Seen).IsEqualTo(seen);
        await Assert.That(read.Boss?.Id).IsEqualTo(boss);
        await Assert.That(listed.Count).IsEqualTo(1);
        await EndAsync(caller, commits);

        await using var after = await harness.Factory.OpenSessionAsync();
        var kept = await after.MemberById(ada).ToListAsync();
        await Assert.That(kept.Count).IsEqualTo(commits ? 1 : 0);
    }

    // The connection of the application is one that it made as it likes, and not the slim one of the factory.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Columns_of_another_type_are_written_and_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();

        var written = await session.AddAccount(
            id,
            "Ada@example.org",
            "10.0.0.1",
            "calm",
            Guid.NewGuid(),
            Guid.NewGuid(),
            "ada"
        );
        var read = await session.GetAsync(new Schema.ColumnTypes.AccountKey(id));

        await Assert.That(read!.Email).IsEqualTo(written.Email);
        await Assert.That(read.Feeling).IsEqualTo("calm");
        await Assert.That(read.Address).IsEqualTo(written.Address);
        await caller.CommitAsync();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Items_of_maps_and_values_of_entities_are_read_in_the_transaction(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        await using var session = caller.Session();
        await MapItemConformanceTests.Fill(session);

        var french = (await session.ItemEntity(1, "fr").ToListAsync()).Single();
        var none = (await session.ItemEntity(1, "de").ToListAsync()).Single();
        var ware = (await session.WareCollections(1).ToListAsync()).Single();
        // Items of maps of values, which are one column, and on SQLite read by its functions of the provider.
        var values = (
            await session
                .ItemValues(1, "a", new DateOnly(2026, 3, 4), Guid.NewGuid(), 2)
                .ToListAsync()
        ).Single();

        await Assert.That(values.Label).IsEqualTo("one");
        await Assert.That(values.Weight).IsEqualTo(2.50m);

        await Assert.That(french.Text).IsEqualTo("Chaise");
        await Assert.That(french.Shaped!.Locale).IsEqualTo("fr");
        await Assert.That(none.Whole).IsNull();
        await Assert.That(none.Shaped).IsNull();
        await Assert.That(ware.Texts.Order()).IsEquivalentTo(["Chair", "Chaise"]);
        await caller.RollbackAsync();
    }

    [Test]
    [Arguments("postgres")]
    public async Task A_commit_on_a_fallen_connection_says_that_nothing_was_committed(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var id = Guid.NewGuid();
        await caller.BeginAsync();
        await using var session = caller.Session();
        var unit = await session.JoinOrBeginTransactionAsync();
        await session.CreateWidget(id, "lost", 1);
        var process = await caller.ScalarAsync("SELECT pg_backend_pid()");
        await harness.ExecuteAsync($"SELECT pg_terminate_backend({process}, 10000)");

        await Assert.That(async () => await caller.NoteAsync("gone")).Throws<DbException>();
        await Assert.That(async () => await unit.CommitAsync()).Throws<LostTransactionException>();

        await unit.DisposeAsync();
        await session.DisposeAsync();
    }

    [Test]
    public async Task A_unit_that_cannot_be_rolled_back_is_logged_as_a_failure()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        var log = new RecordedLog();
        await caller.BeginAsync();
        await using var session = caller.Session(log);
        var unit = await session.JoinOrBeginTransactionAsync();

        await using (var command = caller.Command("SELECT generate_series(1, 2)"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            await unit.DisposeAsync();
        }

        var last = log.Entries[^1];
        await Assert.That(last.Event.Id).IsEqualTo(SqlLogEvents.TransactionFailed);
        await Assert.That(last.Exception!.Message).Contains("Goodb closed the connection");
    }

    // It is of the connections that Goodb opens: on one of the application, the application registers its functions.
    [Test]
    public async Task Sqlite_does_not_configure_a_connection_that_it_did_not_open()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var configured = 0;

        await using var session = GoodbSqlite.CreateSession(
            connection,
            transaction: null,
            new SqliteOptions { ConfigureConnection = _ => configured++ }
        );

        await Assert.That(configured).IsEqualTo(0);
    }

    // The lock of a row (059) is of the transaction of the application, and one taken in a unit goes when that is undone.
    [Test]
    public async Task A_lock_is_held_by_the_transaction_of_the_application()
    {
        await using var harness = await RowLockConformanceTests.SeededAsync();
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();
        await using var session = caller.Session();

        await session.ChoreForUpdate(1).ToListAsync();

        await using (var kept = await session.JoinOrBeginTransactionAsync())
        {
            await session.ChoreForUpdate(2).ToListAsync();
            await kept.CommitAsync();
        }

        await using (await session.JoinOrBeginTransactionAsync())
        {
            await session.ChoreForUpdate(3).ToListAsync();
        }

        await Assert
            .That(await LockOf(harness, 1))
            .IsEqualTo(RowLockConformanceTests.LockNotAvailable);
        await Assert
            .That(await LockOf(harness, 2))
            .IsEqualTo(RowLockConformanceTests.LockNotAvailable);
        await Assert.That(await LockOf(harness, 3)).IsNull();

        await caller.CommitAsync();

        await Assert.That(await LockOf(harness, 1)).IsNull();
        await Assert.That(await LockOf(harness, 2)).IsNull();
    }

    [Test]
    public async Task A_lock_is_refused_where_the_transaction_was_not_given_or_has_ended()
    {
        await using var harness = await RowLockConformanceTests.SeededAsync();
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await using var alone = caller.Session();

        await Assert
            .That(await RefusalOf(async () => await alone.ChoreForUpdate(1).ToListAsync()))
            .Contains("locks rows until its transaction ends");

        await caller.BeginAsync();
        await using var inside = caller.Session();
        var rows = inside.TakeChores(1);
        await caller.CommitAsync();

        await Assert
            .That(await RefusalOf(async () => await rows.ToListAsync()))
            .Contains("has ended");
    }

    [Test]
    public async Task SQLite_refuses_a_lock_in_the_transaction_of_the_application_too()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.ConnectAsync(harness, "sqlite");
        await caller.BeginAsync();
        await using var session = caller.Session();

        await Assert
            .That(async () => await session.ChoreForUpdate(1).ToListAsync())
            .Throws<NotSupportedException>();
    }

    private static async Task<string?> LockOf(ProviderHarness harness, int chore) =>
        await RowLockConformanceTests.RefusalAsync(harness, x => x.ChoreForUpdate(chore));

    private static async Task EndAsync(Caller caller, bool commits)
    {
        if (commits)
        {
            await caller.CommitAsync();
        }
        else
        {
            await caller.RollbackAsync();
        }
    }

    private static async Task<string> RefusalOf<T>(Func<Task<T>> call)
    {
        try
        {
            await call();
        }
        catch (InvalidOperationException refusal)
        {
            return refusal.Message;
        }

        return "nothing was refused";
    }
}
