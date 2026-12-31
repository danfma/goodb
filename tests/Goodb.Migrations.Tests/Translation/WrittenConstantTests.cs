using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.Sqlite;
using Goodb.StoredValues;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// The compiler writes a constant of a collection by itself, since it runs where the providers do not. What it writes
/// has to be what they store, or a view and a data statement compare with a value that no row has.
/// </summary>
public sealed class WrittenConstantTests
{
    private static readonly DateTime Moment = new(638_712_345_678_901_239L);

    [Test]
    public async Task A_text_is_what_the_providers_store()
    {
        var everyAscii = string.Concat(Enumerable.Range(0, 0x100).Select(x => (char)x));

        foreach (var text in new[] { "", "it's", everyAscii, "ação — 日本 😀 \u2028" })
        {
            await AssertSameAsync(new TextConstant(text), "String", text);
        }

        await AssertSameAsync(new CharConstant('"'), "Char", '"');
    }

    [Test]
    public async Task A_number_is_what_the_providers_store()
    {
        await AssertSameAsync(new NumberConstant("255"), "Byte", (byte)255);
        await AssertSameAsync(new NumberConstant("-32768"), "Short", short.MinValue);
        await AssertSameAsync(new NumberConstant("-7"), "Int", -7);
        await AssertSameAsync(new NumberConstant("9223372036854775807"), "Long", long.MaxValue);
        await AssertSameAsync(new BooleanConstant(true), "Bool", true);
        await AssertSameAsync(new BooleanConstant(false), "Bool", false);

        foreach (var text in new[] { "0", "1.50", "-0.0000001", "79228162514264337593543950335" })
        {
            var number = decimal.Parse(text, CultureInfo.InvariantCulture);

            await AssertSameAsync(new NumberConstant(text), "Decimal", number);
        }
    }

    [Test]
    public async Task A_day_a_time_and_a_uuid_are_what_the_providers_store()
    {
        var id = Guid.Parse("0198c1de-7a3b-7c4d-8e5f-a0b1c2d3e4f5");

        await AssertSameAsync(new UuidConstant(id), "Uuid", id);

        await AssertSameAsync(
            new InstantConstant(Moment.Ticks),
            "DateTime",
            DateTime.SpecifyKind(Moment, DateTimeKind.Utc)
        );

        await AssertSameAsync(
            new LocalDateTimeConstant(Moment.Ticks),
            "LocalDateTime",
            WallClockDateTime.From(Moment)
        );

        await AssertSameAsync(
            new DateConstant(new DateTime(33, 4, 5)),
            "Date",
            new DateOnly(33, 4, 5)
        );

        foreach (var time in new[] { new TimeOnly(9, 5), new TimeOnly(Moment.TimeOfDay.Ticks) })
        {
            await AssertSameAsync(new TimeConstant(time.Ticks), "Time", time);
        }
    }

    [Test]
    [Arguments("0")]
    [Arguments("-1.50")]
    [Arguments("0.0000000000000000000000000001")]
    [Arguments("79228162514264337593543950335")]
    public async Task A_decimal_of_a_column_of_SQLite_is_what_the_driver_stores(string text)
    {
        var bind = new SqlBind(new NumberConstant(text), GoodbType.From("Decimal"), []);
        var stored = SqliteColumnText.Decimal(decimal.Parse(text, CultureInfo.InvariantCulture));

        await Assert.That(SqliteWrittenLiteral.Of(bind)).IsEqualTo($"'{stored}'");
    }

    private static async Task AssertSameAsync<T>(SqlInput constant, string type, T value)
    {
        await Assert
            .That(WrittenConstant.Json(constant, type))
            .IsEqualTo(ValueCollectionJson.Value(value));

        await Assert
            .That(WrittenConstant.Key(constant, type))
            .IsEqualTo(ValueCollectionJson.Key(value));
    }
}
