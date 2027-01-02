using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests.Schema.Folded;
using Goodb.Providers.ConformanceTests.Schema.Guards;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The conditions the build takes in a check hold on both databases, as does a literal over two lines.</summary>
public sealed partial class CheckConditionConformanceTests
{
    [Test]
    public async Task A_row_is_taken_or_refused_alike()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddGuarded(1, 5, "a\nb", true);
            var refused = new List<string>();

            foreach (var (id, n, s) in new[] { (2, 0, "c"), (3, 5, "a b") })
            {
                try
                {
                    await session.AddGuarded(id, n, s, true);
                }
                catch (DbException)
                {
                    refused.Add($"refused {id}");
                }
            }

            var rows = await session.GuardedIds().ToListAsync();

            return [.. refused, .. rows.Select(x => $"{x.Id} {x.S}")];
        });

        var expected = new[] { "refused 2", "refused 3", "1 a\nb" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // The checks that 'EnsureCreated' makes of the functions of a text (124). Each row that is refused breaks one of them.
    [Test]
    public async Task A_check_that_calls_functions_of_a_text_takes_and_refuses_alike()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            return
            [
                await ToldOf(() => session.AddLabelled(1, "b", "a_b", null)),
                await ToldOf(() => session.AddLabelled(2, "b", "a_b", "%abc")),
                await ToldOf(() => session.AddLabelled(3, "b", "a_b", "ab")),
                await ToldOf(() => session.AddLabelled(4, "b", " a_b", null)),
                await ToldOf(() => session.AddLabelled(5, "b", "a_b", "abc")),
                await ToldOf(() => session.AddLabelled(6, "b", "a%b", null)),
                await ToldOf(() => session.AddLabelled(7, "c", "a_b", null)),
                await ToldOf(() => session.AddLogin(1, "a@b", "BR")),
                await ToldOf(() => session.AddLogin(2, "A@b", "BR")),
                await ToldOf(() => session.AddLogin(3, "a@b", "Br")),
            ];
        });

        string[] expected =
        [
            "taken",
            "taken",
            "taken",
            "labelled_name",
            "labelled_badge",
            "labelled_words",
            "labelled_words",
            "taken",
            "login_email",
            "login_region",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(sqlite).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    // The name of the check that a write breaks, which both databases say in their message.
    private static async Task<string> ToldOf<TRow>(Func<ValueTask<TRow>> write)
    {
        try
        {
            await write();

            return "taken";
        }
        catch (DbException refused)
        {
            return BrokenCheck().Match(refused.Message).Value;
        }
    }

    [GeneratedRegex("(labelled|login)_(name|badge|words|email|region)")]
    private static partial Regex BrokenCheck();
}
