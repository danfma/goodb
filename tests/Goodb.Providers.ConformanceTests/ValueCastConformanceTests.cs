using Goodb.Providers.ConformanceTests.Schema.ValueCasts;
using Goodb.UserTypes.Domain;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 092: <c>value as Type</c> gives the same on both databases, and never fails for what a text holds.
/// </summary>
public sealed class ValueCastConformanceTests
{
    private const string Key = "0a1b2c3d-4e5f-6a7b-8c9d-0e1f2a3b4c5d";
    private const string DecimalMax = "79228162514264337593543950335";

    private static readonly string LongestTail = new('0', 1097);

    private static readonly TextRow[] Texts =
    [
        new("0")
        {
            Whole = 0,
            Real = 0,
            Exact = 0,
        },
        new("7")
        {
            Whole = 7,
            Real = 7,
            Exact = 7,
        },
        new("-7")
        {
            Whole = -7,
            Real = -7,
            Exact = -7,
        },
        new("255")
        {
            Whole = 255,
            Real = 255,
            Exact = 255,
        },
        new("256")
        {
            Whole = 256,
            Real = 256,
            Exact = 256,
        },
        new("32767")
        {
            Whole = 32767,
            Real = 32767,
            Exact = 32767,
        },
        new("-32768")
        {
            Whole = -32768,
            Real = -32768,
            Exact = -32768,
        },
        new("32768")
        {
            Whole = 32768,
            Real = 32768,
            Exact = 32768,
        },
        new("2147483647")
        {
            Whole = int.MaxValue,
            Real = int.MaxValue,
            Exact = int.MaxValue,
        },
        new("-2147483648")
        {
            Whole = int.MinValue,
            Real = int.MinValue,
            Exact = int.MinValue,
        },
        new("2147483648")
        {
            Whole = 2147483648,
            Real = 2147483648,
            Exact = 2147483648,
        },
        new("9223372036854775807")
        {
            Whole = long.MaxValue,
            Real = 9223372036854775807d,
            Exact = long.MaxValue,
        },
        new("-9223372036854775808")
        {
            Whole = long.MinValue,
            Real = -9223372036854775808d,
            Exact = long.MinValue,
        },
        new("9223372036854775808") { Real = 9223372036854775808d, Exact = 9223372036854775808m },
        new(DecimalMax) { Real = 79228162514264337593543950335d, Exact = decimal.MaxValue },
        new("79228162514264337593543950336") { Real = 79228162514264337593543950336d },
        new("7.9228162514264337593543950335")
        {
            Real = 7.9228162514264337593543950335d,
            Exact = 7.9228162514264337593543950335m,
        },
        new("7.9228162514264337593543950336") { Real = 7.9228162514264337593543950336d },
        new("0.0000000000000000000000000001")
        {
            Real = 1e-28,
            Exact = 0.0000000000000000000000000001m,
        },
        new("0.00000000000000000000000000001") { Real = 1e-29 },
        new("1.5") { Real = 1.5, Exact = 1.5m },
        new("1.50") { Real = 1.5, Exact = 1.50m },
        new("0.1") { Real = 0.1, Exact = 0.1m },
        new("-0.5") { Real = -0.5, Exact = -0.5m },
        new("0.0") { Real = 0, Exact = 0m },
        new("1" + new string('0', 308)) { Real = 1e308 },
        new("1" + new string('0', 309)),
        new("0." + new string('0', 322) + "1") { Real = 1e-323 },
        new("0." + new string('0', 399) + "1"),
        new("1.5" + LongestTail) { Real = 1.5 },
        new("1.5" + LongestTail + "0"),
        new(new string('9', 200_000)),
        new("-0"),
        new("-0.0"),
        new("+7"),
        new("007"),
        new("00"),
        new("01.5"),
        new(" 7"),
        new("7 "),
        new("7\n"),
        new("1 000"),
        new("1,000"),
        new("1_000"),
        new("1.000,5"),
        new("1."),
        new(".5"),
        new("1.2.3"),
        new("1e3"),
        new("1E+3"),
        new("0x1F"),
        new("NaN"),
        new("Infinity"),
        new("-Infinity"),
        new("--7"),
        new("-"),
        new("."),
        new(""),
        new(" "),
        new("٣"),
        new("seven"),
        new(Key) { Uuid = Guid.Parse(Key) },
        new(Key.ToUpperInvariant()),
        new("{" + Key + "}"),
        new(Key.Replace("-", "")),
        new(Key + "\n"),
        new("0a1b2c3d-4e5f-6a7b-8c9d-0e1f2a3b4c5g"),
        new("0a1b2c3d4-e5f-6a7b-8c9d-0e1f2a3b4c5d"),
        new("true") { Bool = true },
        new("false") { Bool = false },
        new("True"),
        new("t"),
        new("yes"),
        new("true "),
        new("2026-12-30") { Date = new DateOnly(2026, 12, 30) },
        new("0001-01-01") { Date = DateOnly.MinValue },
        new("9999-12-31") { Date = DateOnly.MaxValue },
        new("2024-02-29") { Date = new DateOnly(2024, 2, 29) },
        new("2000-02-29") { Date = new DateOnly(2000, 2, 29) },
        new("1900-02-29"),
        new("2025-02-29"),
        new("2025-02-31"),
        new("2025-04-31"),
        new("2025-13-01"),
        new("2025-00-10"),
        new("2025-01-00"),
        new("2025-01-32"),
        new("0000-01-01"),
        new("10000-01-01"),
        new("2025-1-1"),
        new("30/12/2026"),
        new("20261230")
        {
            Whole = 20261230,
            Real = 20261230,
            Exact = 20261230,
        },
        new("2026-12-30T00:00:00"),
        new("today"),
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_number_goes_to_a_wider_one_as_it_is(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.WidenedNumbers();

        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[0].TinyShort).IsEqualTo((short)255);
        await Assert.That(rows[0].TinyDecimal).IsEqualTo(255m);
        await Assert.That(rows[0].SmallFloat).IsEqualTo(-32768f);
        await Assert.That(rows[0].WholeLong).IsEqualTo(int.MaxValue);
        await Assert.That(rows[0].WholeDouble).IsEqualTo(int.MaxValue);
        await Assert.That(rows[0].WholeDecimal).IsEqualTo(int.MaxValue);
        await Assert.That(rows[0].BigDecimal).IsEqualTo(long.MinValue);
        await Assert.That(rows[0].SingleDouble).IsEqualTo((double)0.1f);
        await Assert.That(rows[0].MaybeDecimal).IsNull();
        await Assert.That(rows[1].MaybeDecimal).IsEqualTo(5m);
        await Assert.That(rows[1].WholeRate).IsEqualTo(0);
        await Assert.That(rows[1].ExactRate).IsBetween(0.3333333333m, 0.3333333334m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_whole_number_and_a_uuid_are_written_as_texts(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.NumberTexts();

        await Assert.That(rows[0].Small).IsEqualTo("-32768");
        await Assert.That(rows[0].Whole).IsEqualTo("2147483647");
        await Assert.That(rows[0].Big).IsEqualTo("-9223372036854775808");
        await Assert.That(rows[0].Maybe).IsNull();
        await Assert.That(rows[1].Maybe).IsEqualTo("5");
        await Assert.That(rows[0].Key).IsEqualTo(Key);
        await Assert.That(rows[1].Label).IsEqualTo("A-1");
        await Assert.That(rows[0].Back).IsEqualTo(Guid.Parse(Key));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_scalar_goes_to_its_base_and_back_as_it_is(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.ScalarCasts())[0];

        await Assert.That(row.Plain).IsEqualTo(12.50m);
        await Assert.That(row.OfLet).IsEqualTo(12.50m);
        await Assert.That(row.Priced).IsEqualTo(int.MaxValue);
        await Assert.That(row.Address).IsEqualTo("ada@example.com");
        await Assert.That(row.Email).IsEqualTo(Email.From("ada@example.com"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_text_is_the_value_that_it_writes_or_null(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.ReadTexts();

        await Assert.That(rows.Count).IsEqualTo(Texts.Length);

        using var _ = Assert.Multiple();

        for (var i = 0; i < Texts.Length; i++)
        {
            var expected = Texts[i];
            var row = rows[i];
            var text = expected.Text.Length > 60 ? expected.Text[..60] + "…" : expected.Text;

            await Assert.That(row.AsByte).IsEqualTo(expected.Within<byte>()).Because(text);
            await Assert.That(row.AsShort).IsEqualTo(expected.Within<short>()).Because(text);
            await Assert.That(row.AsInt).IsEqualTo(expected.Within<int>()).Because(text);
            await Assert.That(row.AsLong).IsEqualTo(expected.Whole).Because(text);
            await Assert.That(row.AsFloat).IsEqualTo(expected.Single).Because(text);
            await Assert.That(row.AsDouble).IsEqualTo(expected.Real).Because(text);
            await Assert.That(row.AsDecimal).IsEqualTo(expected.Exact).Because(text);

            await Assert
                .That(row.AsDecimal?.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .IsEqualTo(expected.Exact is null ? null : expected.Text)
                .Because(text);

            await Assert.That(row.AsUuid).IsEqualTo(expected.Uuid).Because(text);
            await Assert.That(row.AsBool).IsEqualTo(expected.Bool).Because(text);
            await Assert.That(row.AsDate).IsEqualTo(expected.Date).Because(text);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_of_another_type_gives_the_same(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCastColumn(1, 42, Guid.Parse(Key), "17", 42);

        if (provider == "postgres")
        {
            // As another tool may have written them.
            await harness.ExecuteAsync(
                "UPDATE value_casts.cast_column SET number = 42.00, key = upper(key)"
            );
        }

        var row = (await session.CastColumns())[0];

        await Assert.That(row.Number).IsEqualTo("42");
        await Assert.That(row.Next).IsEqualTo("43");
        await Assert.That(row.Total).IsEqualTo("42");
        await Assert.That(row.Key).IsEqualTo(Key);
        await Assert.That(row.Code).IsEqualTo(17);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_computed_from_a_column_with_a_scale_has_the_digits_of_its_type(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCastColumn(1, 42, Guid.Parse(Key), "17", 42);

        if (provider == "postgres")
        {
            await harness.ExecuteAsync("UPDATE value_casts.cast_column SET key = upper(key)");
        }

        var row = (await session.ComputedColumns())[0];
        var group = (await session.ComputedGroups())[0];

        using var _ = Assert.Multiple();

        await Assert.That(row.Plain).IsEqualTo("42");
        await Assert.That(row.Next).IsEqualTo("43");
        await Assert.That(row.Fallback).IsEqualTo("43");
        await Assert.That(row.Choice).IsEqualTo("43");
        await Assert.That(row.OtherChoice).IsEqualTo("43");
        await Assert.That(row.Greatest).IsEqualTo("43");
        await Assert.That(row.DistinctGreatest).IsEqualTo("43");
        await Assert.That(row.OfLet).IsEqualTo("43");
        await Assert.That(row.Key).IsEqualTo(Key);
        await Assert.That(group.Next).IsEqualTo("43");
        await Assert.That(group.Greatest).IsEqualTo("43");
        await Assert.That(group.Count).IsEqualTo("1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_cast_reads_in_every_clause(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var above = await session.TextsAbove(9223372036854775807m);

        await Assert
            .That(above.Select(x => Texts[x.Id].Text))
            .IsEquivalentTo(
                [DecimalMax, "9223372036854775808"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );

        var found = await session.TextsThatAre(Guid.Parse(Key), new DateOnly(2024, 2, 29));

        await Assert.That(found.Select(x => Texts[x.Id].Text)).IsEquivalentTo([Key, "2024-02-29"]);

        var wholes = Texts.Select(x => x.Within<int>()).OfType<int>().Order().ToList();

        await Assert
            .That((await session.DistinctWholeTexts()).Select(x => x.Value!.Value))
            .IsEquivalentTo(wholes, TUnit.Assertions.Enums.CollectionOrdering.Matching);

        await Assert
            .That((await session.SumOfTexts()).Total)
            .IsEqualTo((int)wholes.Sum(x => (long)x));

        var numbers = await session.NumbersWithText("2147483647", 1, null);

        await Assert.That(numbers.Select(x => x.Id)).IsEquivalentTo([1, 2]);
        await Assert.That(numbers[0].Given).IsEqualTo(1m);
        await Assert.That(numbers[0].Absent).IsNull();

        var joined = await session.NumbersJoinedWithTexts();

        await Assert
            .That(joined.Select(x => (x.Number, Texts[x.Text].Text)))
            .IsEquivalentTo([(1, "2147483647")]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_stores_what_is_cast(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.NoteNumbers(2, 2)).IsEqualTo(0);
        await Assert.That(await session.NoteNumbers(2, 1)).IsEqualTo(1);

        var stored = await session.GetAsync(new CastNumberKey(2));

        await Assert.That(stored!.Note).IsEqualTo("1");
        await Assert.That(stored.Price).IsEqualTo(0.25m);

        // The text of before: an empty one is no number.
        await Assert.That(stored.Maybe).IsNull();

        await session.NoteNumbers(2, 1);

        await Assert.That((await session.GetAsync(new CastNumberKey(2)))!.Maybe).IsEqualTo(1);
    }

    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var email = Email.From("ada@example.com");

        await session.AddCastNumber(
            1,
            byte.MaxValue,
            short.MinValue,
            int.MaxValue,
            long.MinValue,
            0.1f,
            null,
            Guid.Parse(Key),
            12.50m,
            email
        );

        await session.AddCastNumber(2, 1, 1, 1, 1, 1, 5, Guid.Parse(Key), 1m, email);

        for (var i = 0; i < Texts.Length; i++)
        {
            await session.AddCastText(i, Texts[i].Text);
        }

        return harness;
    }

    /// <summary>A text, and what it is as each type; null where it is none.</summary>
    private sealed record TextRow(string Text)
    {
        public long? Whole { get; init; }

        public double? Real { get; init; }

        public decimal? Exact { get; init; }

        public Guid? Uuid { get; init; }

        public bool? Bool { get; init; }

        public DateOnly? Date { get; init; }

        // Read from the text, since a Double on the way would round twice.
        public float? Single
        {
            get
            {
                if (Real is null)
                {
                    return null;
                }

                var read = float.Parse(Text, System.Globalization.CultureInfo.InvariantCulture);

                return float.IsFinite(read) && (read != 0 || Real == 0) ? read : null;
            }
        }

        public T? Within<T>()
            where T : struct, System.Numerics.IBinaryInteger<T>, System.Numerics.IMinMaxValue<T> =>
            Whole is { } whole
            && whole >= long.CreateChecked(T.MinValue)
            && whole <= long.CreateChecked(T.MaxValue)
                ? T.CreateChecked(whole)
                : null;
    }
}
