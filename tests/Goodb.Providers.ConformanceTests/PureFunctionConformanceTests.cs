using Goodb.Providers.ConformanceTests.Schema.NestedLets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 111: a function gives the same rows with <c>@pure</c> and without it, wherever its value is written.
/// </summary>
public sealed class PureFunctionConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_named_query_read_twice(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyRowsTwice()).Select(x => (x.Id, x.Twice, x.N)).ToList();
        var anew = (await session.AnewRowsTwice()).Select(x => (x.Id, x.Twice, x.N)).ToList();

        await Assert
            .That(
                pure.SequenceEqual([
                    (1, 2, 1),
                    (1, 2, 1),
                    (2, 4, 2),
                    (2, 4, 2),
                    (3, 6, 3),
                    (3, 6, 3),
                    (4, 8, 4),
                    (4, 8, 4),
                    (5, 10, 5),
                    (5, 10, 5),
                ])
            )
            .IsTrue();

        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_named_query_in_a_loop(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyRowsOfEachOwner())
            .Select(x => $"{x.Id} {x.N} {x.Most} {string.Join(',', x.Ids)}")
            .ToList();

        var anew = (await session.AnewRowsOfEachOwner())
            .Select(x => $"{x.Id} {x.N} {x.Most} {string.Join(',', x.Ids)}")
            .ToList();

        await Assert
            .That(pure.SequenceEqual(["1 2 4 2,4", "2 1 6 6", "3 1 8 8", "4 1 10 10"]))
            .IsTrue();

        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_before_the_main_from(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyBeforeFrom()).Select(x => (x.Id, x.Five)).ToList();
        var anew = (await session.AnewBeforeFrom()).Select(x => (x.Id, x.Five)).ToList();

        await Assert.That(pure.SequenceEqual([(1, 5), (2, 5), (3, 5), (4, 5)])).IsTrue();
        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_of_a_view(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyView()).Select(x => (x.Id, x.Five, x.Rest)).ToList();
        var anew = (await session.AnewView()).Select(x => (x.Id, x.Five, x.Rest)).ToList();

        await Assert
            .That(pure.SequenceEqual([(1, 5, 4), (2, 5, 3), (3, 5, 2), (4, 5, 1), (5, 5, 0)]))
            .IsTrue();

        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_in_parentheses(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyInParentheses()).Select(x => (x.Id, x.N)).ToList();
        var anew = (await session.AnewInParentheses()).Select(x => (x.Id, x.N)).ToList();

        await Assert.That(pure.SequenceEqual([(1, 1), (2, 3), (3, 5), (4, 5)])).IsTrue();
        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_after_from(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyAfterFrom()).Select(x => (x.Id, x.Five)).ToList();
        var anew = (await session.AnewAfterFrom()).Select(x => (x.Id, x.Five)).ToList();

        await Assert.That(pure.SequenceEqual([(1, 5), (2, 5), (3, 5), (4, 5), (5, 5)])).IsTrue();
        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_argument_that_a_body_reads_twice(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var pure = (await session.PurelyArgument()).Select(x => (x.Id, x.Square)).ToList();
        var anew = (await session.AnewArgument()).Select(x => (x.Id, x.Square)).ToList();

        await Assert.That(pure.SequenceEqual([(2, 16), (3, 36), (4, 64), (5, 100)])).IsTrue();
        await Assert.That(anew.SequenceEqual(pure)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_has_a_place_where_another_has_none(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var squares = await session.PurelyOnASide();

        await Assert
            .That(squares.Select(x => x.Square).SequenceEqual([0, 0, 36, 64, 100]))
            .IsTrue();

        var counts = await session.PurelyInParenthesesOnASide();
        await Assert.That(counts.Select(x => x.N).SequenceEqual([0, 3, 5, 5])).IsTrue();
    }
}
