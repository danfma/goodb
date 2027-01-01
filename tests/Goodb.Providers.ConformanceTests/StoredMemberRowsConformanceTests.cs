using System.Text.Json;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.StoredMembers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 116: a statement that carries the rows of an entity, as a <c>let</c> that it computes once does, carries the
/// members of its type, and the column that the table keeps is none of them. What reads the member of such a row gives the
/// same as over a table without the column.
/// </summary>
public sealed class StoredMemberRowsConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_a_let_before_the_from_holds_give_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await FilledAsync(harness);
        using var all = Assert.Multiple();

        await SameAsync(session.HeldLines, session.HeldPlainLines);
        await SameAsync(session.HeldDistinctLines, session.HeldDistinctPlainLines);
        await SameAsync(session.HeldLinesWithin, session.HeldPlainLinesWithin);
        await SameAsync(session.HeldLinesByAHeldOne, session.HeldPlainLinesByAHeldOne);
        await SameAsync(session.HeldLinesInOneRow, session.HeldPlainLinesInOneRow);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_a_let_inside_the_loop_holds_give_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await FilledAsync(harness);
        using var all = Assert.Multiple();

        await SameAsync(session.HeldLinesOfEach, session.HeldPlainLinesOfEach);

        await SameAsync(
            x => session.HeldLinesOfEachInACondition(3, x),
            x => session.HeldPlainLinesOfEachInACondition(3, x)
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_a_part_of_the_query_chooses_give_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await FilledAsync(harness);
        using var all = Assert.Multiple();

        await SameAsync(session.PickedLines, session.PickedPlainLines);
        await SameAsync(session.PickedBySize, session.PickedPlainBySize);
        await SameAsync(session.PagedLines, session.PagedPlainLines);
        await SameAsync(session.PagedWholeLines, session.PagedWholePlainLines);
        await SameAsync(session.LayeredLines, session.LayeredPlainLines);
        await SameAsync(session.CombinedLines, session.CombinedPlainLines);
        await SameAsync(session.OneSourceLines, session.OneSourcePlainLines);
        await SameAsync(session.JoinedLines, session.JoinedPlainLines);
        await SameAsync(session.GroupedLines, session.GroupedPlainLines);
        await SameAsync(session.GroupedLinesByNet, session.GroupedPlainLinesByNet);
        await SameAsync(session.GroupedLinesOfParents, session.GroupedPlainLinesOfParents);
        await SameAsync(session.LineShapes, session.PlainLineShapes);
        await SameAsync(x => session.LinesOver(3, x), x => session.PlainLinesOver(3, x));

        await Assert
            .That(Said(await session.OneLine(3)))
            .IsEqualTo(Said(await session.OnePlainLine(3)));
    }

    [Test]
    public async Task Rows_that_are_locked_are_chosen_by_the_member()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await FilledAsync(harness);
        await using var transaction = await session.BeginTransactionAsync();

        await SameAsync(session.LockedLines, session.LockedPlainLines);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_a_mutation_chooses_and_gives_are_the_same(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await FilledAsync(harness);
        using var all = Assert.Multiple();

        await SameAsync(
            x => session.RaiseFirstLines(2, x),
            x => session.RaiseFirstPlainLines(2, x)
        );

        await SameAsync(session.RaiseLinesByOthers, session.RaisePlainLinesByOthers);

        await SameAsync(
            x => session.PutLine(3, 1, 4, 2m, x),
            x => session.PutPlainLine(3, 1, 4, 2m, x)
        );

        var rows = new[] { new NewLine(4, 2, 9, 1m), new NewLine(9, 2, 3, 1m) };

        await SameAsync(x => session.PutLines(rows, x), x => session.PutPlainLines(rows, x));

        await SameAsync(
            x => session.PutOrAddLine(1, 1, 2, 1m, x),
            x => session.PutOrAddPlainLine(1, 1, 2, 1m, x)
        );

        await SameAsync(x => session.DropLines(4, x), x => session.DropPlainLines(4, x));
        await SameAsync(session.LineShapes, session.PlainLineShapes);
    }

    private static async Task<ISession> FilledAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await session.AddTill(1);
        await session.AddTill(2);
        await session.AddTill(3);

        var rows = new (
            int Id,
            int Till,
            int? Parent,
            int Amount,
            int? Discount,
            decimal Price,
            string? Note
        )[]
        {
            (1, 1, null, 10, 2, 1.25m, null),
            (2, 1, 1, 3, null, 2m, "a note"),
            (3, 1, 1, 8, 1, 0.5m, null),
            (4, 2, 3, 6, 6, 3m, ""),
            (5, 2, null, 2, null, 10m, "b"),
            (6, 2, 5, 4, 1, 1m, null),
        };

        foreach (var x in rows)
        {
            await session.AddLine(x.Id, x.Till, x.Parent, x.Amount, x.Discount, x.Price, x.Note);

            await session.AddPlainLine(
                x.Id,
                x.Till,
                x.Parent,
                x.Amount,
                x.Discount,
                x.Price,
                x.Note
            );
        }

        return session;
    }

    private static async Task SameAsync<TKept, TComputed>(
        Func<CancellationToken, ValueTask<TKept>> kept,
        Func<CancellationToken, ValueTask<TComputed>> computed
    )
    {
        var expected = Said(await computed(CancellationToken.None));

        await Assert.That(expected.Length).IsGreaterThan("[]".Length);
        await Assert.That(Said(await kept(CancellationToken.None))).IsEqualTo(expected);
    }

    private static string Said<T>(T rows) => JsonSerializer.Serialize(rows);
}
