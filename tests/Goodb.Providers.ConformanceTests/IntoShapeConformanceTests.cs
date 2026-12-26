using Goodb.Providers.ConformanceTests.Schema.Dispatch;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>046: types of the user are filled with what generated records are filled with, on both databases.</summary>
public sealed class IntoShapeConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_types_of_the_user_hold_what_the_records_hold(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        foreach (var id in (int[])[1, 2])
        {
            var plain = (await session.DispatchPlain(id).ToListAsync()).Single();
            var typed = (await session.DispatchTyped(id).ToListAsync()).Single();

            await Assert.That(Written(typed)).IsEqualTo(Written(plain));
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_was_written_is_what_the_types_of_the_user_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var first = (await session.DispatchTyped(1).ToListAsync()).Single();
        var second = (await session.DispatchTyped(2).ToListAsync()).Single();

        await Assert
            .That(Written(first))
            .IsEqualTo("A-1|10 Ann annie|11 Bo -|100:2,101:5|201:1,200:2|fragile|red|7/1,8/1");
        await Assert.That(Written(second)).IsEqualTo("A-2|10 Ann annie|none|||||");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_of_a_type_of_the_user_compares_by_the_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var parcel = (await session.DispatchTyped(1).ToListAsync()).Single();

        // A struct and a class: neither the other members nor the reference of the class tell elements apart.
        await Assert.That(parcel.Lines.Contains(new ParcelLine(100, 99))).IsTrue();
        await Assert.That(parcel.Lines.Contains(new ParcelLine(999, 2))).IsFalse();
        await Assert.That(parcel.Slots.Contains(new ParcelSlot(1, new ParcelCrate(7)))).IsTrue();
        await Assert.That(parcel.Slots.Contains(new ParcelSlot(1, new ParcelCrate(9)))).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Queries_in_parentheses_and_of_a_group_build_types_of_the_user(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var summary = (await session.DispatchSummary(1).ToListAsync()).Single();
        var found = (await session.DispatchCatalog.ByCode("A-2").ToListAsync()).Single();

        await Assert.That(summary.Code).IsEqualTo("A-1");
        await Assert.That(summary.Lines.SequenceEqual([new(100, 2), new(101, 5)])).IsTrue();
        await Assert.That(summary.Stops.SequenceEqual([new(201, 1), new(200, 2)])).IsTrue();
        await Assert.That(found.Addressee.Name).IsEqualTo("Ann");
    }

    private static async Task Fill(Goodb.Abstractions.Sessions.ISession session)
    {
        await session.AddAddressee(10, "Ann", new HashSet<string> { "annie" });
        await session.AddAddressee(11, "Bo", new HashSet<string>());
        await session.AddCrate(7);
        await session.AddCrate(8);
        await session.AddDispatch(1, "A-1", 10);
        await session.AddDispatch(2, "A-2", 10);
        await session.ReferDispatch(1, 11);
        await session.AddDispatchLine(100, 1, 2);
        await session.AddDispatchLine(101, 1, 5);
        await session.AddDispatchStop(200, 1, 2);
        await session.AddDispatchStop(201, 1, 1);
        await session.AddDispatchRemark(300, 1, "fragile");
        await session.AddDispatchMark(400, 1, "red");
        await session.AddDispatchSlot(1, 7, 1);
        await session.AddDispatchSlot(1, 8, 1);
    }

    private static string Written(Parcel x) =>
        Written(
            x.Code,
            $"{x.Addressee.Id} {x.Addressee.Name} {Joined(x.Addressee.Aliases)}",
            x.Referrer is { } referrer
                ? $"{referrer.Id} {referrer.Name} {Joined(referrer.Aliases)}"
                : "none",
            x.Lines.Select(y => $"{y.Id}:{y.Quantity}"),
            x.Stops.Select(y => $"{y.Id}:{y.Position}"),
            x.Remarks.Select(y => y.Text),
            x.Marks.Select(y => y.Value.Name),
            x.Slots.Select(y => $"{y.Crate.Id}/{y.Number}")
        );

    private static string Written(DispatchPlainResult x) =>
        Written(
            x.Code,
            $"{x.Addressee.Id} {x.Addressee.Name} {Joined(x.Addressee.Aliases)}",
            x.Referrer is { } referrer
                ? $"{referrer.Id} {referrer.Name} {Joined(referrer.Aliases)}"
                : "none",
            x.Lines.Select(y => $"{y.Id}:{y.Quantity}"),
            x.Stops.Select(y => $"{y.Id}:{y.Position}"),
            x.Remarks.Select(y => y.Text),
            x.Marks.Select(y => y.Value.Name),
            x.Slots.Select(y => $"{y.Crate.Id}/{y.Number}")
        );

    // A list keeps its order; what is of no order is sorted here.
    private static string Written(
        string code,
        string addressee,
        string referrer,
        IEnumerable<string> lines,
        IEnumerable<string> stops,
        IEnumerable<string> remarks,
        IEnumerable<string> marks,
        IEnumerable<string> slots
    ) =>
        string.Join(
            '|',
            code,
            addressee,
            referrer,
            Sorted(lines),
            string.Join(',', stops),
            Sorted(remarks),
            Sorted(marks),
            Sorted(slots)
        );

    private static string Sorted(IEnumerable<string> values) => string.Join(',', values.Order());

    private static string Joined(IReadOnlySet<string> values) =>
        values.Count == 0 ? "-" : Sorted(values);
}
