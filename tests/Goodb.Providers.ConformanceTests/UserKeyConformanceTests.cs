using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence.Accounts;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 045: a key of a type of the user that the database fills. The text of the type, <c>usr_1</c>, is not the number that
/// is stored, so that no conversion can be forgotten.
/// </summary>
public sealed class UserKeyConformanceTests
{
    [Test]
    public async Task The_key_is_an_identity_column_on_postgres()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var columns = await harness.RowsAsync(
            """
            select table_name, column_name, data_type, coalesce(identity_generation, '-')
            from information_schema.columns
            where table_schema = 'accounts' and column_name in ('id', 'owner_id')
            order by table_name, column_name
            """
        );

        await Assert
            .That(
                columns.SequenceEqual([
                    "badge id bigint ALWAYS",
                    "badge owner_id bigint -",
                    "user id bigint ALWAYS",
                ])
            )
            .IsTrue();
    }

    [Test]
    public async Task The_key_is_the_rowid_on_sqlite()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        var table = (
            await harness.RowsAsync("select sql from sqlite_master where name = 'accounts.user'")
        ).Single();

        await Assert.That(table).Contains("\"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_returns_the_generated_key_as_the_type_of_the_user(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // The types that are written out, here and below, are what the compiler holds each unit to.
        // An insert without 'returning' gives the row, and 'returning u.id' the key alone.
        var ada = await session.AddUser("Ada");
        UserId bob = await session.AddUserReturning("Bob");

        await Assert.That(ada.Id).IsEqualTo(UserId.From(1));
        await Assert.That(ada.Id.Text).IsEqualTo("usr_1");
        await Assert.That(bob).IsEqualTo(UserId.From(2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_foreign_key_and_a_parameter_of_it_have_the_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddUser("Ada");
        var bob = await session.AddUserReturning("Bob");

        var added = await session.AddBadge(bob);
        var found = (await session.BadgesOf(bob).ToListAsync()).Single();
        UserId owner = found.OwnerId;
        var users = await session.UsersOf([bob, UserId.From(1)]).ToListAsync();

        await Assert.That(found.Id).IsEqualTo(added.Id);
        await Assert.That(added.OwnerId).IsEqualTo(bob);
        await Assert.That(owner).IsEqualTo(bob);
        await Assert.That(await session.BadgesOf(UserId.From(1)).ToListAsync()).IsEmpty();
        await Assert.That(users.Select(x => x.Name).SequenceEqual(["Ada", "Bob"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_is_compared_with_the_key_of_a_with_binding(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var ada = await session.AddUserReturning("Ada");
        var bob = await session.AddUserReturning("Bob");
        await session.AddBadge(ada);
        await session.AddBadge(bob);

        var removed = await session.Leave(ada);

        await Assert.That(removed).IsEqualTo(1);
        await Assert.That(await session.BadgesOf(ada).ToListAsync()).IsEmpty();
        await Assert.That((await session.BadgesOf(bob).ToListAsync()).Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Overwrite_gives_the_key_and_get_reads_by_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var id = UserId.From(42);

        var imported = await session.ImportUser(id, "Carol");
        var read = await session.GetAsync<User>(id);

        await Assert.That(imported.Id).IsEqualTo(id);
        await Assert.That(read!.Id).IsEqualTo(id);
        await Assert.That(read.Name).IsEqualTo("Carol");
        await Assert.That(await session.GetAsync<User>(UserId.From(43))).IsNull();

        // The number that is stored is no key of the type.
        await Assert
            .That(async () => await session.GetAsync<User>(42L))
            .Throws<InvalidCastException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_with_binding_hands_the_generated_key_to_the_next_insert(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddUser("Ada");

        var badge = await session.JoinWithBadge("Bob");
        var other = await session.JoinReturning("Carol");

        await Assert.That(badge!.OwnerId).IsEqualTo(UserId.From(2));
        await Assert.That(other!.OwnerId).IsEqualTo(UserId.From(3));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_conflict_returns_the_key_of_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var id = UserId.From(42);

        var saved = await session.SaveUser(id, "Ada");
        var again = await session.SaveUser(id, "Augusta");
        var named = await session.NameUser("bob", "Bob");
        var renamed = await session.NameUser("bob", "Robert");
        UserId? claimed = await session.ClaimHandle("carol", "Carol");
        UserId? refused = await session.ClaimHandle("bob", "Mallory");

        await Assert.That(saved).IsEqualTo(id);
        await Assert.That(again).IsEqualTo(id);
        await Assert.That((await session.GetAsync<User>(id))!.Name).IsEqualTo("Augusta");
        await Assert.That(renamed).IsEqualTo(named);
        await Assert.That((await session.GetAsync<User>(named))!.Name).IsEqualTo("Robert");
        await Assert.That(claimed).IsNotNull();
        await Assert.That(claimed).IsNotEqualTo(named);
        await Assert.That(refused).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_scalar_without_a_csharp_type_is_a_parameter_of_its_base(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.NameUser("ada", "Ada");
        await session.NameUser("bob", "Bob");

        var handle = "bob";
        var one = await session.UserByHandle(handle).ToListAsync();
        var both = await session.UsersByHandles(["ada", "bob"], null).ToListAsync();
        var filtered = await session.UsersByHandles(["ada", "bob"], handle).ToListAsync();

        // The parameter checks no constraint of the scalar: a text that is too long matches no row.
        var none = await session.UserByHandle("far too long a handle").ToListAsync();

        await Assert.That(one.Single().Name).IsEqualTo("Bob");
        await Assert.That(both.Select(x => x.Name).SequenceEqual(["Ada", "Bob"])).IsTrue();
        await Assert.That(filtered.Select(x => x.Name).SequenceEqual(["Bob"])).IsTrue();
        await Assert.That(none).IsEmpty();

        // The database does.
        await Assert
            .That(async () => await session.NameUser("far too long a handle", "Eve"))
            .Throws<Exception>();
    }
}
