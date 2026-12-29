using System;
using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Rack;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A collection with a table (048) written by a session over a connection of the application (051).</summary>
public sealed class CollectionTableSessionConformanceTests
{
    private const string NoValues = "a session over your own connection holds no";

    private static readonly Address Home = new("Main", 1, null);

    [Test]
    [Arguments("postgres", true)]
    [Arguments("postgres", false)]
    [Arguments("sqlite", true)]
    [Arguments("sqlite", false)]
    public async Task The_items_are_kept_or_dropped_with_what_the_application_wrote(
        string provider,
        bool commits
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        await caller.NoteAsync("before");

        await using (var session = caller.Session())
        {
            await session.AddFilledProduct(
                1,
                "chair",
                new Dictionary<string, string> { ["en"] = "Chair" },
                new HashSet<string> { "wood" },
                ["cut"]
            );
            await session.TagProduct(1, "oak");
        }

        await caller.NoteAsync("after");
        await EndAsync(caller, commits);

        await using var read = await harness.Factory.OpenSessionAsync();
        var products = await read.ProductValues(1).ToListAsync();

        await Assert.That(products.Count).IsEqualTo(commits ? 1 : 0);
        await Assert.That(products.Sum(x => x.Tags.Count)).IsEqualTo(commits ? 2 : 0);
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(commits ? 2 : 0);
    }

    // What refuses an item does so before the row of the owner is written, which the transaction would keep.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_item_is_refused_before_the_owner_is_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddFullCustomer(1, [Home], new Dictionary<string, Address>());

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.AddAddresses(1, [null!]))
                .Throws<ArgumentException>();
            await transaction.CommitAsync();
        }

        var kept = (await session.CustomerVersion(1).ToListAsync()).Single();

        await Assert.That(kept.Version).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task One_missing_item_is_refused_before_the_owner_is_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddFullCustomer(1, [Home], new Dictionary<string, Address>());

        await session.AddFilledProduct(
            1,
            "chair",
            new Dictionary<string, string>(),
            new HashSet<string>(),
            []
        );

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.AddAddress(1, null!))
                .Throws<ArgumentNullException>();

            await Assert
                .That(async () => await session.SetPlace(1, "home", null!))
                .Throws<ArgumentNullException>();

            await Assert
                .That(async () => await session.TagProduct(1, null!))
                .Throws<ArgumentNullException>();

            await transaction.CommitAsync();
        }

        var customer = (await session.CustomerVersion(1).ToListAsync()).Single();
        var product = (await session.ProductVersion(1).ToListAsync()).Single();

        await Assert.That(customer.Version).IsEqualTo(0);
        await Assert.That(product.Version).IsEqualTo(0);
    }

    // The statement of the owner succeeds, and one over the items fails: the savepoint of the unit takes both back.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_that_fails_at_its_items_takes_nothing_of_the_application(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using (var own = await harness.Factory.OpenSessionAsync())
        {
            await own.AddFullCustomer(1, [Home], new Dictionary<string, Address>());
        }

        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        await caller.NoteAsync("before");
        var tooLong = Home with { Street = new string('s', 41) };

        await using (var session = caller.Session())
        {
            // The items that leave are deleted before the one that is refused is inserted.
            await Assert
                .That(async () => await session.SetAddresses(1, [tooLong]))
                .Throws<DbException>();
            await Assert
                .That(async () =>
                    await session.AddFullCustomer(2, [tooLong], new Dictionary<string, Address>())
                )
                .Throws<DbException>();
        }

        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await using var read = await harness.Factory.OpenSessionAsync();
        var kept = (await read.CustomerAddresses(1).ToListAsync()).Single();

        await Assert.That(kept.Addresses.Single().Street).IsEqualTo("Main");
        await Assert.That(kept.Version).IsEqualTo(0);
        await Assert.That(await read.CustomerAddresses(2).ToListAsync()).IsEmpty();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
    }

    // A session over a connection holds no session values (041): the owner is refused, and with it its tables.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_unit_reaches_the_items_of_an_owner_with_a_policy(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        var log = new RecordedLog();
        await caller.BeginAsync();
        await caller.NoteAsync("before");
        var operation = new OperationKey(Guid.NewGuid(), 1);
        var tags = new HashSet<string> { "planted" };

        await using var session = caller.Session(log);

        Func<Task>[] units =
        [
            async () => await session.IsolatedFolders().ToListAsync(),
            async () => await session.IsolatedFoldersTagged("x").ToListAsync(),
            async () => await session.IsolatedAddFolder(1, tags, ["planted"]),
            async () => await session.IsolatedTagFolder(1, "planted"),
            async () => await session.IsolatedRetagFolder(1, tags),
            async () => await session.IsolatedUntagFolders("planted"),
            async () => await session.IsolatedDropFolder(1),
            async () => await session.GetAsync(new FolderKey(1)),
            async () => await session.TenantKeyShifts().ToListAsync(),
            async () => await session.TenantKeyAddShift(operation, 1, tags),
            async () => await session.TenantKeyTagShift(operation, 1, "planted"),
        ];

        foreach (var unit in units)
        {
            await Assert
                .That((await Assert.That(unit).Throws<InvalidOperationException>())!.Message)
                .Contains(NoValues);
        }

        await Assert.That(log.Entries).IsEmpty();
        await caller.NoteAsync("after");
        await caller.CommitAsync();
        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
    }

    private static Task EndAsync(Caller caller, bool commits) =>
        commits ? caller.CommitAsync() : caller.RollbackAsync();
}
