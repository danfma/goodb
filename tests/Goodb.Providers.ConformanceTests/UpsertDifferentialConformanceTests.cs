using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Differential;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What the differential tests of 025 found, written in the update of <c>on conflict</c>: each value is what the
/// same expression is in C#, on PostgreSQL and on SQLite.
/// </summary>
public sealed class UpsertDifferentialConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D1_a_whole_number_is_compared_with_a_decimal_exactly(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider, n: 1);

        await Assert.That(await probe.Session.ProbeExact(1, 1.0000000000000000001m)).IsEqualTo(2);
        await Assert.That(await probe.Session.ProbeExact(1, 1.00m)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D3_a_whole_number_is_converted_to_the_real_number(string provider)
    {
        // 2^24 + 1 as a float is 2^24.
        await using var probe = await Probes.CreateAsync(provider, n: 16_777_217);

        await Assert.That(await probe.Session.ProbeConverted(1, 16_777_216f)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D4_a_value_written_twice_is_bound_in_its_place(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider, n: 4, text: "bc");

        await Assert.That(await probe.Session.ProbeBoundTwice(1, "abc", 4m, 7)).IsEqualTo(1);
        await Assert.That(await probe.Session.ProbeBoundTwice(1, "abz", 4m, 7)).IsEqualTo(7);
        await Assert.That(await probe.Session.ProbeBoundTwice(1, "abc", 5m, 8)).IsEqualTo(8);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D5_a_literal_with_a_fraction_alone_is_a_double(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider);

        // As doubles, 0.1 + 0.2 is greater than 0.3.
        await Assert.That(await probe.Session.ProbeLiterals(1)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D6_a_decimal_beyond_a_decimal_is_ordered_by_its_number(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider, d: -decimal.MaxValue);

        await Assert.That(await probe.Session.ProbeBeyond(1)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D7_a_concatenation_is_compared_with_a_char(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider, text: "bc");

        await Assert.That(await probe.Session.ProbeJoined(1, 'x')).IsEqualTo(1);
        await Assert.That(await probe.Session.ProbeJoined(1, 'z')).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D8_an_empty_list_test_is_a_constant(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider);

        await Assert.That(await probe.Session.ProbeNothing(1)).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task D9_a_text_compares_as_text_around_a_decimal_comparison(string provider)
    {
        await using var probe = await Probes.CreateAsync(provider, d: 1m, text: "1.00");

        await Assert.That(await probe.Session.ProbePicked(1, "1.0")).IsEqualTo(2);
        await Assert.That(await probe.Session.ProbePicked(1, "1.00")).IsEqualTo(1);
    }

    // A database holding the one row that the units change.
    private sealed class Probes : IAsyncDisposable
    {
        private readonly ProviderHarness _harness;

        private Probes(ProviderHarness harness, ISession session)
        {
            _harness = harness;
            Session = session;
        }

        public ISession Session { get; }

        public static async Task<Probes> CreateAsync(
            string provider,
            int n = 0,
            decimal d = 0m,
            string text = ""
        )
        {
            var harness = await ProviderHarness.CreateAsync(provider);
            var session = await harness.Factory.OpenSessionAsync();
            await session.AddProbe(1, n, d, text, 'a');

            return new Probes(harness, session);
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await _harness.DisposeAsync();
        }
    }
}
