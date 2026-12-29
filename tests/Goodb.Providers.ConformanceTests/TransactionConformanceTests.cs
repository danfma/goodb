using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Explicit transactions (017): each unit commits on its own unless the caller began a transaction, which
/// every call on the session then joins. Asserted identically on PostgreSQL and SQLite.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class TransactionConformanceTests(bool logged)
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Unit_outside_a_transaction_commits_on_its_own(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        await using var writer = await harness.Factory.OpenSessionAsync();

        await writer.CreateWidget(id, "alone", 1);

        await Assert.That(await WidgetExists(harness, id)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Disposing_without_commit_rolls_back_every_call(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var (first, second, after) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateWidget(first, "one", 1);
            await transaction.Session.CreateWidget(second, "two", 2);
            await Assert.That(await session.GetAsync(new WidgetKey(first))).IsNotNull();
        }

        await Assert.That(await session.GetAsync(new WidgetKey(first))).IsNull();
        await Assert.That(await WidgetExists(harness, second)).IsFalse();

        await session.CreateWidget(after, "after", 3);
        await Assert.That(await WidgetExists(harness, after)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Commit_persists_and_the_session_can_begin_again(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var (committed, rolledBack) = (Guid.NewGuid(), Guid.NewGuid());
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateWidget(committed, "kept", 1);
            await transaction.CommitAsync();
            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateWidget(rolledBack, "dropped", 1);
            await transaction.RollbackAsync();
        }

        await Assert.That(await WidgetExists(harness, committed)).IsTrue();
        await Assert.That(await WidgetExists(harness, rolledBack)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Second_transaction_on_the_same_session_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.BeginTransactionAsync())
            .Throws<InvalidOperationException>();

        await transaction.CommitAsync();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Disposing_the_session_rolls_back_its_active_transaction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        var session = await harness.Factory.OpenSessionAsync();
        var transaction = await session.BeginTransactionAsync();
        await session.CreateWidget(id, "lost", 1);

        await session.DisposeAsync();
        await transaction.DisposeAsync();

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    // PostgreSQL answers the COMMIT of a failed transaction with a rollback that the driver reports as success.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Transaction_with_a_failed_call_cannot_be_committed(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateWidget(id, "first", 1);
            await Assert.That(await Fails(() => session.CreateWidget(id, "duplicate", 1))).IsTrue();
            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task With_block_outside_a_transaction_is_all_or_nothing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var (kept, lost, article) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateAuthorWithArticle(kept, "Ada", article, "Notes");

        // The author insert succeeds; the article insert then violates its primary key.
        var failed = await Fails(() =>
            session.CreateAuthorWithArticle(lost, "Bob", article, "Copy")
        );

        await Assert.That(failed).IsTrue();
        await Assert.That(await AuthorExists(harness, kept)).IsTrue();
        await Assert.That(await AuthorExists(harness, lost)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task With_block_joins_the_active_transaction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var (kept, dropped) = (Guid.NewGuid(), Guid.NewGuid());
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CreateAuthorWithArticle(kept, "Ada", Guid.NewGuid(), "Notes");
            await transaction.CommitAsync();
        }

        await using (await session.BeginTransactionAsync())
        {
            await session.CreateAuthorWithArticle(dropped, "Bob", Guid.NewGuid(), "Draft");
        }

        await Assert.That(await AuthorExists(harness, kept)).IsTrue();
        await Assert.That(await AuthorExists(harness, dropped)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Joined_part_left_without_commit_forbids_the_outer_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var outer = await session.BeginTransactionAsync())
        {
            await using (await session.JoinOrBeginTransactionAsync())
            {
                await session.CreateWidget(id, "part", 1);
            }

            await Assert
                .That(async () => await outer.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await WidgetExists(harness, id)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Joined_commit_fails_when_the_outer_can_no_longer_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var outer = await session.BeginTransactionAsync();
        await session.CreateWidget(id, "first", 1);
        await using var joined = await session.JoinOrBeginTransactionAsync();

        await Assert.That(await Fails(() => session.CreateWidget(id, "duplicate", 1))).IsTrue();

        await Assert
            .That(async () => await joined.CommitAsync())
            .Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_read_by_key_sees_the_latest_write(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        var id = Guid.NewGuid();
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.CreateWidget(id, "counted", 1);
        await Assert.That(await QuantityOf(session, id)).IsEqualTo(1);

        await session.SetWidgetQuantity(id, 2);
        await Assert.That(await QuantityOf(session, id)).IsEqualTo(2);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.SetWidgetQuantity(id, 3);
            await Assert.That(await QuantityOf(session, id)).IsEqualTo(3);
            await session.SetWidgetQuantity(id, 4);
            await Assert.That(await QuantityOf(session, id)).IsEqualTo(4);
            await transaction.CommitAsync();
        }

        await Assert.That(await QuantityOf(session, id)).IsEqualTo(4);
    }

    // PostgreSQL only: SQLite allows a single writer at a time.
    [Test]
    public async Task Two_sessions_hold_independent_transactions()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        var (kept, dropped) = (Guid.NewGuid(), Guid.NewGuid());
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();

        await using (var keeping = await first.BeginTransactionAsync())
        await using (var dropping = await second.BeginTransactionAsync())
        {
            await keeping.Session.CreateWidget(kept, "kept", 1);
            await dropping.Session.CreateWidget(dropped, "dropped", 1);
            await keeping.CommitAsync();
        }

        await Assert.That(await WidgetExists(harness, kept)).IsTrue();
        await Assert.That(await WidgetExists(harness, dropped)).IsFalse();
    }

    private static async Task<int> QuantityOf(ISession session, Guid id) =>
        (await session.GetAsync(new WidgetKey(id)))!.Quantity;

    private static async Task<bool> WidgetExists(ProviderHarness harness, Guid id) =>
        await Exists(harness.Factory, new WidgetKey(id));

    private static async Task<bool> AuthorExists(ProviderHarness harness, Guid id) =>
        await Exists(harness.Factory, new AuthorKey(id));

    private static async Task<bool> Exists<TEntity>(
        ISessionFactory factory,
        IEntityKey<TEntity> key
    )
        where TEntity : class
    {
        await using var session = await factory.OpenSessionAsync();
        return await session.GetAsync(key) is not null;
    }

    private static async Task<bool> Fails<TResult>(Func<ValueTask<TResult>> call)
    {
        try
        {
            await call();
            return false;
        }
        catch (System.Data.Common.DbException)
        {
            return true;
        }
    }
}
