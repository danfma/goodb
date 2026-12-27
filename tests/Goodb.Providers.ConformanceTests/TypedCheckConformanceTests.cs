using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.SqlChecksTyped;
using Goodb.UserTypes.Domain;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Checks written in SQL (061) over members that another feature gives a type.</summary>
public sealed class TypedCheckConformanceTests
{
    private const string Sender = "ada@example.org";
    private const string Note = "short";

    private static readonly Guid Id = new("0a000000-0000-4000-8000-00000000000a");
    private static readonly byte[] Digest = [1, 2, 3, 4];

    [Test]
    [Arguments("postgres", false)]
    [Arguments("sqlite", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", true)]
    public async Task A_row_that_every_check_allows_is_read_as_an_item_of_a_map(
        string provider,
        bool logged
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBox(1);
        await session.AddLetter(Id, 1, 7, Email.From(Sender), Note, Digest);

        var found = (await session.LetterOfBox(1, 7).ToListAsync()).Single();

        await Assert.That(found.Item!.Sender).IsEqualTo(Email.From(Sender));
        await Assert.That(found.Item.Digest.ToArray()).IsEquivalentTo(Digest);
        await Assert.That(found.Notes).IsEquivalentTo([Note]);
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("sqlite", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", true)]
    public async Task A_row_that_a_check_refuses_is_reported_by_its_name(
        string provider,
        bool logged
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider, logged);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBox(1);

        await RefusedAsync(session, "letter_number", number: 0);
        await RefusedAsync(session, "letter_sender", sender: "a@b.c");
        await RefusedAsync(session, "letter_not_root", sender: "root@example.org");
        await RefusedAsync(session, "letter_note", note: "much too long");
        await RefusedAsync(session, "letter_digest", digest: [1, 2, 3]);
        await RefusedAsync(session, "letter_blank", digest: [0, 0, 0, 0]);
    }

    [Test]
    public async Task A_check_of_PostgreSQL_over_a_type_of_the_user_holds_there_alone()
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");
        await using var onPostgres = await postgres.Factory.OpenSessionAsync();
        await using var onSqlite = await sqlite.Factory.OpenSessionAsync();
        await onPostgres.AddBox(1);
        await onSqlite.AddBox(1);

        await onSqlite.AddLetter(Id, 1, 1, Email.From("nobody@example.org"), Note, Digest);

        await RefusedAsync(onPostgres, "mail_named", sender: "nobody@example.org");
    }

    private static async Task RefusedAsync(
        ISession session,
        string name,
        int number = 1,
        string sender = Sender,
        string note = Note,
        byte[]? digest = null
    ) =>
        await Assert
            .That(async () =>
                await session.AddLetter(Id, 1, number, Email.From(sender), note, digest ?? Digest)
            )
            .ThrowsException()
            .And.HasMessageContaining(name);
}
