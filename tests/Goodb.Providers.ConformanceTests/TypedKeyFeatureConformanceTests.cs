using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence.Registry;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 045: typed keys, a reference compared with a key and a scalar as a parameter, beside column types (044), policies
/// (041), items of maps and collections read from an entity (047), Bytes (054) and the log of statements (050).
/// </summary>
public sealed class TypedKeyFeatureConformanceTests
{
    private static readonly MemberId North = MemberId.From(
        new Guid("11111111-1111-1111-1111-111111111111")
    );

    private static readonly MemberId South = MemberId.From(
        new Guid("22222222-2222-2222-2222-222222222222")
    );

    private static readonly MemberId Ada = MemberId.From(
        new Guid("aaaaaaaa-0000-0000-0000-000000000001")
    );

    private static readonly MemberId Bob = MemberId.From(
        new Guid("bbbbbbbb-0000-0000-0000-000000000002")
    );

    private static readonly Email Inbox = Email.From("inbox@example.org");

    private static readonly Guid Shelf = new("cccccccc-0000-0000-0000-000000000003");

    [Test]
    public async Task The_columns_of_the_keys_have_the_types_that_are_named()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var columns = await harness.RowsAsync(
            """
            select table_name, column_name, data_type, coalesce(identity_generation, '-')
            from information_schema.columns
            where table_schema = 'registry' and table_name = 'entry'
              and column_name in ('id', 'account_id', 'mailbox_id', 'locker_id')
            order by column_name
            """
        );

        await Assert
            .That(
                columns.SequenceEqual([
                    "entry account_id character varying -",
                    "entry id bigint ALWAYS",
                    "entry locker_id character varying -",
                    "entry mailbox_id character varying -",
                ])
            )
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_to_a_key_of_a_column_type_is_compared_with_the_key(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));
        await SeedAsync(session);

        var ofAda = await session.EntriesOf(Ada).ToListAsync();
        var ofBase = await session.EntriesOfBase(Ada.Value).ToListAsync();
        var others = await session.EntriesOutside(Ada).ToListAsync();
        var mailed = await session.EntriesInMailbox(Inbox).ToListAsync();
        var every = await session.EntriesInMailbox(null).ToListAsync();
        var kept = await session.EntriesInLocker(Shelf).ToListAsync();

        await Assert.That(ofAda.Select(x => x.Account.Id)).IsEquivalentTo([Ada]);
        await Assert.That(ofBase.Single().Id).IsEqualTo(ofAda.Single().Id);
        await Assert.That(others.Single().Account.Id).IsEqualTo(Bob);
        await Assert.That(mailed.Single().Mailbox?.Id).IsEqualTo(Inbox);
        await Assert.That(every.Count).IsEqualTo(2);
        await Assert.That(kept.Single().Locker?.Id).IsEqualTo(Shelf);
    }

    // 059: another session may lock the rows of another account, and none of these.
    [Test]
    public async Task Rows_found_by_a_reference_are_locked_and_no_others()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var sessions = await ApplicationAsync(harness, "postgres");
        await using var session = await sessions.OpenSessionAsync(Of(North));
        await using var other = await sessions.OpenSessionAsync(Of(North));
        await SeedAsync(session);
        await using var transaction = await session.BeginTransactionAsync();
        var locked = await session.EntriesToFile(Ada).ToListAsync();

        await using var waiting = await other.BeginTransactionAsync();
        var free = await other.EntriesToFile(Bob).ToListAsync();

        await Assert.That(locked).IsNotEmpty();
        await Assert.That(locked.All(x => x.Account.Id == Ada)).IsTrue();
        await Assert.That(free).IsNotEmpty();

        await Assert
            .That(async () => await other.EntriesToFile(Ada).ToListAsync())
            .Throws<PostgresException>()
            .WithMessageContaining("55P03");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_with_binding_of_a_key_of_a_column_type_is_compared(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));
        await SeedAsync(session);

        var removed = await session.CloseAccount(Ada, "closed");

        await Assert.That(removed).IsEqualTo(1);
        await Assert.That(await session.EntriesOf(Ada).ToListAsync()).IsEmpty();
        await Assert.That((await session.EntriesOf(Bob).ToListAsync()).Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_scalar_over_bytes_is_a_parameter(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));
        await SeedAsync(session);
        await session.AddBareEntry(Ada);

        var one = await session.EntriesPrinted([1, 2]).ToListAsync();

        var both = await session
            .EntriesPrintedIn([
                [1, 2],
                [3],
            ])
            .ToListAsync();

        await Assert.That(one.Single().Account.Id).IsEqualTo(Ada);
        await Assert.That(both.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_generated_key_of_a_table_with_a_policy_has_the_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));

        var folder = await session.AddFolder("letters");
        UserId id = folder.Id;
        var document = await session.OpenFolder("bills", "march");
        await session.AddAccount(Ada, "ada");
        var assigned = await session.AssignFolder(id, Ada);
        var ofAda = await session.FoldersOf(Ada).ToListAsync();

        await Assert.That(folder.Tenant).IsEqualTo(North);
        await Assert.That(id).IsEqualTo(UserId.From(1));
        await Assert.That(document!.Folder.Id).IsEqualTo(UserId.From(2));
        await Assert.That(assigned!.Id).IsEqualTo(id);
        await Assert.That(ofAda.Single().Id).IsEqualTo(id);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_and_the_values_of_an_owner_with_a_typed_key_are_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));
        var folder = await session.AddFolder("letters");
        var march = await session.AddDocument(folder.Id, "march");
        await session.AddDocument(folder.Id, "april");

        var contents = (await session.FolderContents(folder.Id).ToListAsync()).Single();
        var found = (await session.FolderDocument(folder.Id, "march").ToListAsync()).Single();
        var missed = (await session.FolderDocument(folder.Id, "may").ToListAsync()).Single();
        var documents = await session.DocumentsOf(folder.Id).ToListAsync();
        var holding = await session.FoldersHolding("march", folder.Id).ToListAsync();
        var lacking = await session.FoldersHolding("may", folder.Id).ToListAsync();
        var emptied = await session.EmptyFolder(folder.Id);

        await Assert.That(contents.Id).IsEqualTo(folder.Id);
        await Assert.That(contents.Tenant).IsEqualTo(North);
        await Assert.That(contents.Titles).IsEquivalentTo(["march", "april"]);
        await Assert.That(contents.Documents.Count).IsEqualTo(2);
        await Assert.That(found.Id).IsEqualTo(folder.Id);
        await Assert.That(found.Document!.Id).IsEqualTo(march!.Id);
        await Assert.That(missed.Document).IsNull();
        await Assert.That(documents.Count).IsEqualTo(2);
        await Assert.That(holding.Single().Id).IsEqualTo(folder.Id);
        await Assert.That(lacking).IsEmpty();
        await Assert.That(emptied).IsEqualTo(2);
    }

    // SQLite runs '@postgres::policy' without holding it, so only PostgreSQL isolates.
    [Test]
    public async Task The_policy_holds_the_rows_of_the_typed_keys_to_their_tenant()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var sessions = await ApplicationAsync(harness, "postgres");
        await using var north = await sessions.OpenSessionAsync(Of(North));
        await using var south = await sessions.OpenSessionAsync(Of(South));

        var ours = await north.AddFolder("ours");
        var theirs = await south.AddFolder("theirs");

        await Assert.That(theirs.Id).IsNotEqualTo(ours.Id);
        await Assert.That(await south.FolderContents(ours.Id).ToListAsync()).IsEmpty();
        await Assert.That((await north.FolderContents(ours.Id).ToListAsync()).Count).IsEqualTo(1);
        await Assert.That(await south.GetAsync(new FolderKey(ours.Id))).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_logged_session_binds_the_typed_keys_and_keeps_their_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();
        await using var sessions = await ApplicationAsync(harness, provider, log);

        await using var session = await sessions.OpenSessionAsync(Of(North));
        await SeedAsync(session);
        var folder = await session.OpenFolder("bills", "march");
        log.Clear();

        var found = await session.EntriesOf(Ada).ToListAsync();
        var mailed = await session.EntriesInMailbox(Inbox).ToListAsync();
        var documents = await session.DocumentsOf(folder!.Folder.Id).ToListAsync();

        await Assert.That(found.Count + mailed.Count + documents.Count).IsEqualTo(3);
        await Assert.That(log.Entries).IsNotEmpty();

        await Assert
            .That(
                log.Entries.Any(x =>
                    x.Message.Contains(Inbox.Value) || x.Message.Contains(Ada.Value.ToString())
                )
            )
            .IsFalse();
    }

    // 062: the tenant of the key, of a type of the user, is the one of the session.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_typed_tenant_of_a_key_comes_from_the_session(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));

        var first = new RackKey(North, 1);
        var added = await session.AddRack(1, "first");
        var crate = await session.AddCrate(10, first);
        var loose = await session.AddCrate(11, null);
        await session.AddRackWithCrate(2, "second", 20);
        var put = await session.PutRack(1, "renamed");
        var crates = await session.CratesOn(first).ToListAsync();
        var others = await session.CratesOn(new RackKey(North, 2)).ToListAsync();

        await Assert.That(added.Tenant).IsEqualTo(North);
        await Assert.That(crate.Tenant).IsEqualTo(North);
        await Assert.That(loose.Tenant).IsEqualTo(North);
        await Assert.That(put.Tenant).IsEqualTo(North);
        await Assert.That(put.Label).IsEqualTo("renamed");
        await Assert.That(crates.Single().Number).IsEqualTo(10);
        await Assert.That(others.Single().Number).IsEqualTo(20);
    }

    [Test]
    public async Task The_same_number_is_another_row_for_another_typed_tenant()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var sessions = await ApplicationAsync(harness, "postgres");
        await using var north = await sessions.OpenSessionAsync(Of(North));
        await using var south = await sessions.OpenSessionAsync(Of(South));

        await north.PutRack(1, "north");
        var put = await south.PutRack(1, "south");
        var kept = await north.GetAsync<Rack>(new RackKey(North, 1));

        await Assert.That(put.Tenant).IsEqualTo(South);
        await Assert.That(kept!.Label).IsEqualTo("north");

        await Assert
            .That(async () => await north.AddCrate(10, new RackKey(South, 1)))
            .Throws<SharedPartMismatchException>();
    }

    // 062: the column goes as it is, a parameter of the type of the user is cast, and a missing one stays missing.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_function_of_a_column_type_takes_a_typed_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var sessions = await ApplicationAsync(harness, provider);
        await using var session = await sessions.OpenSessionAsync(Of(North));
        await session.AddAccount(Ada, "ada");

        var lengths = (await session.AccountLengths(Bob, null).ToListAsync()).Single();

        await Assert.That(lengths.Stored).IsEqualTo(36);
        await Assert.That(lengths.Given).IsEqualTo(36);
        await Assert.That(lengths.Missing).IsNull();
    }

    private static RegistrySessionValues Of(MemberId tenant) => new() { Tenant = tenant };

    // The sessions of the application: on PostgreSQL as a role that the policy of the folders holds.
    private static async Task<ISessionFactory> ApplicationAsync(
        ProviderHarness harness,
        string provider,
        RecordedLog? log = null
    )
    {
        if (provider == "sqlite")
        {
            return GoodbSqlite.CreateSessionFactory(
                harness.ConnectionString,
                log?.ForSqlite() ?? new SqliteOptions()
            );
        }

        var role = $"reg_{Guid.NewGuid():N}";

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'isolated' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA registry TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA registry TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "isolated",
        }.ConnectionString;

        return GoodbPostgres.CreateSessionFactory(
            connection,
            log?.ForPostgreSql() ?? new PostgreSqlOptions()
        );
    }

    // An entry of Ada, with every reference, and one of Bob, in another mailbox and locker.
    private static async Task SeedAsync(ISession session)
    {
        var other = Email.From("other@example.org");
        var drawer = Guid.NewGuid();
        await session.AddAccount(Ada, "ada");
        await session.AddAccount(Bob, "bob");
        await session.AddMailbox(Inbox, "in");
        await session.AddMailbox(other, "out");
        await session.AddLocker(Shelf, "shelf");
        await session.AddLocker(drawer, "drawer");
        await session.AddEntry(Ada, Inbox, Shelf, [1, 2]);
        await session.AddEntry(Bob, other, drawer, [3]);
    }
}
