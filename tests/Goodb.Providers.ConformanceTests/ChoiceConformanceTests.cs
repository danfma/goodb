using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Agenda;
using Goodb.Providers.ConformanceTests.Schema.Library;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Bound values outside <c>where</c>, and computed values that reach other statements (025).</summary>
public sealed class ChoiceConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_assembled_at_run_time_binds_its_selected_values_and_keys(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Assert.That(await Scores(session.Ranked(2, 100))).IsEqualTo("1:120 3:146 2:130");
        await Assert.That(await Scores(session.Ranked(2, 100, x: "t"))).IsEqualTo("3:146 2:130");

        await Assert.That(await Scores(session.Ranked(2, 100, x: "t", take: 1))).IsEqualTo("3:146");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_takes_part_in_arithmetic(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Assert.That(await session.TakePages(id: 1, @from: 2)).IsEqualTo(10 + (14 * 2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_filters_by_text_through_a_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.DescribeBook(2, "s", 1, 1);

        await Assert.That(await session.ShoutEditedBy("An")).IsEqualTo(1);

        var without = await session.SubtitlesWithoutLength().ToListAsync();

        await Assert.That(string.Join(",", without.Select(x => x.Id))).IsEqualTo("1,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_choice_of_wall_clock_times_reads_as_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var nine = new DateTime(2024, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);
        var ten = nine.AddHours(1);
        await session.AddShop(1, nine);
        await session.AddVisit(1, nine, 1);
        await session.AddVisit(2, ten, 1);

        var before = await session.VisitEnds(nine, nine).ToListAsync();

        await Assert.That(Times(before.Select(x => x.End))).IsEqualTo("09:00Unspecified");

        await Assert
            .That(await session.CloseVisits(ten.AddMinutes(-30), ten.AddHours(1)))
            .IsEqualTo(2);

        var after = await session.VisitEnds(nine, nine).ToListAsync();

        await Assert.That(Times(after.Select(x => x.End))).IsEqualTo("09:30Unspecified");
        await Assert.That(Times(after.Select(x => x.Latest))).IsEqualTo("09:00Unspecified");
    }

    private static string Times(IEnumerable<DateTime> times) =>
        string.Join(" ", times.Select(x => FormattableString.Invariant($"{x:HH:mm}{x.Kind}")));

    private static async Task SeedAsync(ISession session)
    {
        await session.AddAuthor(1, "Ann");
        await session.AddBook(1, "one", 'o', 10, 3m, 1);
        await session.AddBook(2, "two", 't', 15, 2m, 1);
        await session.AddBook(3, "three", 't', 23, 1m, 1);
    }

    private static async Task<string> Scores(IAsyncEnumerable<RankedResult> rows) =>
        string.Join(" ", (await rows.ToListAsync()).Select(x => $"{x.Id}:{x.Score}"));
}
