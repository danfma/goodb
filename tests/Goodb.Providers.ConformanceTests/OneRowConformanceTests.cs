using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.OneRow;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What <c>into</c> builds of the one row of a query.</summary>
public readonly record struct MemberBadge(int Id, string Name);

/// <summary>
/// <c>select one</c> and <c>returning one</c> (114) give the row or null, and a write without the word gives every row
/// that it changed.
/// </summary>
public sealed class OneRowConformanceTests
{
    private static readonly Guid Token = new("0199f3a0-0000-7000-8000-000000000001");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_gives_the_row_that_its_key_names(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That((await session.MemberByEmail("ada@example.com"))!.Name).IsEqualTo("Ada");
        await Assert.That(await session.TokenByEmail("ada@example.com")).IsEqualTo(Token);
        await Assert.That(await session.NameByEmail("ada@example.com")).IsEqualTo("Ada");

        await Assert
            .That(await session.BadgeByEmail("bea@example.com"))
            .IsEqualTo(new MemberBadge(2, "Bea"));

        await Assert
            .That(await session.OrderOfDay(new MemberKey(1), 2))
            .IsEqualTo(new OrderOfDayResult(11, "Ada"));

        await Assert.That((await session.DearestOrder())!.Id).IsEqualTo(11);

        var found = await session.MemberWithOrders(1);

        await Assert.That(found!.Name).IsEqualTo("Ada");
        await Assert.That(found.Orders.Select(x => x.Id)).IsEquivalentTo([10, 11]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_that_finds_no_row_gives_null(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.MemberByEmail("nobody")).IsNull();
        await Assert.That(await session.TokenByEmail("nobody")).IsNull();
        await Assert.That(await session.NameByEmail("nobody")).IsNull();
        await Assert.That(await session.BadgeByEmail("nobody")).IsNull();
        await Assert.That(await session.NicknameByEmail("nobody")).IsNull();
        await Assert.That(await session.OrderOfDay(new MemberKey(1), 2)).IsNull();
        await Assert.That(await session.DearestOrder()).IsNull();
        await Assert.That(await session.MemberWithOrders(1)).IsNull();
        await Assert.That(await session.LastOrderOf(1)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_value_in_an_object_is_not_a_missing_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await session.NicknameByEmail("ada@example.com"))
            .IsEqualTo(new NicknameByEmailResult(null));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_in_parentheses_gives_its_object_or_null_in_each_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var members = await session.LastOrders();
        var (ada, bea) = (members[0], members[1]);

        await Assert.That(members.Count).IsEqualTo(2);
        await Assert.That(ada.Last!.Id).IsEqualTo(11);
        await Assert.That(ada.Last.Note).IsNull();
        await Assert.That(ada.Last.Marks).IsEquivalentTo(["a", "b"]);
        await Assert.That(ada.Total).IsEqualTo(70);
        await Assert.That(ada.FirstDay!.Id).IsEqualTo(10);

        await Assert.That(bea.Last).IsNull();
        await Assert.That(bea.Total).IsNull();
        await Assert.That(bea.FirstDay).IsNull();

        await Assert.That((await session.LastOrderOf(1))!.Last!.Id).IsEqualTo(11);
        await Assert.That((await session.LastOrderOf(2))!.Last).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_with_the_word_gives_the_row_or_null(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That((await session.RenameOne(1, "Ada L."))!.Name).IsEqualTo("Ada L.");
        await Assert.That(await session.RenameOne(9, "nobody")).IsNull();
        await Assert.That(await session.RaiseFirst(5)).IsEqualTo(10);
        await Assert.That(await session.LabelOne(1, "x")).IsEqualTo(Token);
        await Assert.That(await session.LabelOne(9, "x")).IsNull();
        await Assert.That(await session.DropOrder(10)).IsEqualTo(new DropOrderResult(10, null));
        await Assert.That(await session.DropOrder(10)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_without_the_word_gives_every_row_that_it_changed(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await session.RenameAll(1, "same"))
            .IsEquivalentTo([new RenameAllResult(1, "same"), new RenameAllResult(2, "same")]);

        await Assert.That((await session.RenameAll(2, "one")).Count).IsEqualTo(1);
        await Assert.That(await session.RenameAll(9, "none")).IsEmpty();

        await Assert.That(await session.LabelAll(1, "x")).IsEquivalentTo([1, 2]);
        await Assert.That(await session.LabelAll(2, "y")).IsEquivalentTo([2]);
        await Assert.That(await session.LabelAll(9, "z")).IsEmpty();

        await Assert.That(await session.DropOrdersOf(new MemberKey(1))).IsEquivalentTo([30, 70]);
        await Assert.That(await session.DropOrdersOf(new MemberKey(1))).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_of_a_statement_that_travels_with_others_all_come(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var renamed = await session.AddAndRename(3, "cid@example.com", Token, 2);

        await Assert
            .That(renamed)
            .IsEquivalentTo([new AddAndRenameResult(2, null), new AddAndRenameResult(3, null)]);

        await Assert.That(await session.AddAndRename(4, "dot@example.com", Token, 9)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_holds_the_value_of_the_one_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await session.OrderAs("bea@example.com", 20, 7, Marks());

        await Assert
            .That(async () => await session.OrderAs("nobody", 21, 8, Marks()))
            .Throws<InvalidOperationException>();

        var last = (await session.LastOrders())[0].Last!;

        await Assert.That(last.Id).IsEqualTo(20);
        await Assert.That(last.Note).IsEqualTo("Bea");
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        var ada = new MemberKey(1);

        await session.AddMember(1, "ada@example.com", "Ada", Token);
        await session.AddMember(2, "bea@example.com", "Bea", Guid.Empty);
        await session.AddOrder(10, ada, 1, 30, Marks());
        await session.AddOrder(11, ada, 2, 70, Marks("a", "b"));

        return session;
    }

    private static HashSet<string> Marks(params string[] marks) => [.. marks];
}
