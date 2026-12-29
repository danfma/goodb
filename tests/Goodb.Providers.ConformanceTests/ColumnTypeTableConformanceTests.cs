using Goodb.Providers.ConformanceTests.Schema.SizedTypes;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 079: every line of the table of column types, on PostgreSQL: written, read, compared, ordered, in a typed array, in a
/// key and in a reference.
/// </summary>
public sealed class ColumnTypeTableConformanceTests
{
    [Test]
    public async Task ShortSmallint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ShortSmallint).IsEqualTo((short)-32768);
        await Assert.That(held.Single(x => x.Id == 2).ShortSmallint).IsEqualTo((short)32767);

        await Assert
            .That((await session.SameShortSmallint((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowShortSmallint((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedShortSmallint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShortInteger_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ShortInteger).IsEqualTo((short)-32768);
        await Assert.That(held.Single(x => x.Id == 2).ShortInteger).IsEqualTo((short)32767);

        await Assert
            .That((await session.SameShortInteger((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowShortInteger((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedShortInteger()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShortBigint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ShortBigint).IsEqualTo((short)-32768);
        await Assert.That(held.Single(x => x.Id == 2).ShortBigint).IsEqualTo((short)32767);

        await Assert
            .That((await session.SameShortBigint((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowShortBigint((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedShortBigint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShortNumeric_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ShortNumeric).IsEqualTo((short)-32768);
        await Assert.That(held.Single(x => x.Id == 2).ShortNumeric).IsEqualTo((short)32767);

        await Assert
            .That((await session.SameShortNumeric((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowShortNumeric((short)32767)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedShortNumeric()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ByteSmallint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ByteSmallint).IsEqualTo((byte)2);
        await Assert.That(held.Single(x => x.Id == 2).ByteSmallint).IsEqualTo((byte)255);

        await Assert
            .That((await session.SameByteSmallint((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowByteSmallint((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedByteSmallint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ByteInteger_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ByteInteger).IsEqualTo((byte)2);
        await Assert.That(held.Single(x => x.Id == 2).ByteInteger).IsEqualTo((byte)255);

        await Assert
            .That((await session.SameByteInteger((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowByteInteger((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedByteInteger()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ByteBigint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ByteBigint).IsEqualTo((byte)2);
        await Assert.That(held.Single(x => x.Id == 2).ByteBigint).IsEqualTo((byte)255);

        await Assert
            .That((await session.SameByteBigint((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowByteBigint((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedByteBigint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ByteNumeric_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.ByteNumeric).IsEqualTo((byte)2);
        await Assert.That(held.Single(x => x.Id == 2).ByteNumeric).IsEqualTo((byte)255);

        await Assert
            .That((await session.SameByteNumeric((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowByteNumeric((byte)255)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedByteNumeric()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task IntInteger_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.IntInteger).IsEqualTo(int.MinValue);
        await Assert.That(held.Single(x => x.Id == 2).IntInteger).IsEqualTo(int.MaxValue);

        await Assert
            .That((await session.SameIntInteger(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowIntInteger(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedIntInteger()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task IntBigint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.IntBigint).IsEqualTo(int.MinValue);
        await Assert.That(held.Single(x => x.Id == 2).IntBigint).IsEqualTo(int.MaxValue);

        await Assert
            .That((await session.SameIntBigint(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowIntBigint(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedIntBigint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task IntNumeric_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.IntNumeric).IsEqualTo(int.MinValue);
        await Assert.That(held.Single(x => x.Id == 2).IntNumeric).IsEqualTo(int.MaxValue);

        await Assert
            .That((await session.SameIntNumeric(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowIntNumeric(int.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedIntNumeric()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task LongBigint_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.LongBigint).IsEqualTo(long.MinValue);
        await Assert.That(held.Single(x => x.Id == 2).LongBigint).IsEqualTo(long.MaxValue);

        await Assert
            .That((await session.SameLongBigint(long.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowLongBigint(long.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedLongBigint()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task LongNumeric_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.LongNumeric).IsEqualTo(long.MinValue);
        await Assert.That(held.Single(x => x.Id == 2).LongNumeric).IsEqualTo(long.MaxValue);

        await Assert
            .That((await session.SameLongNumeric(long.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowLongNumeric(long.MaxValue)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedLongNumeric()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DecimalNumeric_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.DecimalNumeric).IsEqualTo(-79228162514264337593543950335m);

        await Assert
            .That(held.Single(x => x.Id == 2).DecimalNumeric)
            .IsEqualTo(79228162514264337593543950335m);

        await Assert
            .That(
                (
                    await session.SameDecimalNumeric(79228162514264337593543950335m)
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (
                    await session.BelowDecimalNumeric(79228162514264337593543950335m)
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedDecimalNumeric()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DecimalNumeric204_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.DecimalNumeric204).IsEqualTo(-9999999999999999.9999m);

        await Assert
            .That(held.Single(x => x.Id == 2).DecimalNumeric204)
            .IsEqualTo(9999999999999999.9999m);

        await Assert
            .That(
                (await session.SameDecimalNumeric204(9999999999999999.9999m)).Select(
                    x => x.Id
                )
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (await session.BelowDecimalNumeric204(9999999999999999.9999m)).Select(
                    x => x.Id
                )
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedDecimalNumeric204()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FloatReal_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.FloatReal).IsEqualTo(-3.4028235e38f);
        await Assert.That(held.Single(x => x.Id == 2).FloatReal).IsEqualTo(3.4028235e38f);

        await Assert
            .That((await session.SameFloatReal(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowFloatReal(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedFloatReal()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FloatFloat4_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.FloatFloat4).IsEqualTo(0.1f);
        await Assert.That(held.Single(x => x.Id == 2).FloatFloat4).IsEqualTo(3.4028235e38f);

        await Assert
            .That((await session.SameFloatFloat4(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowFloatFloat4(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedFloatFloat4()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FloatFloat8_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.FloatFloat8).IsEqualTo(0.1f);
        await Assert.That(held.Single(x => x.Id == 2).FloatFloat8).IsEqualTo(3.4028235e38f);

        await Assert
            .That((await session.SameFloatFloat8(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowFloatFloat8(3.4028235e38f)).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedFloatFloat8()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DoubleFloat8_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.DoubleFloat8).IsEqualTo(0.1d);

        await Assert
            .That(held.Single(x => x.Id == 2).DoubleFloat8)
            .IsEqualTo(1.7976931348623157e308d);

        await Assert
            .That(
                (await session.SameDoubleFloat8(1.7976931348623157e308d)).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (await session.BelowDoubleFloat8(1.7976931348623157e308d)).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedDoubleFloat8()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CharText_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.CharText).IsEqualTo(' ');
        await Assert.That(held.Single(x => x.Id == 2).CharText).IsEqualTo('z');

        await Assert
            .That((await session.SameCharText('z')).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowCharText('z')).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedCharText()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CharVarchar_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.CharVarchar).IsEqualTo(' ');
        await Assert.That(held.Single(x => x.Id == 2).CharVarchar).IsEqualTo('z');

        await Assert
            .That((await session.SameCharVarchar('z')).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowCharVarchar('z')).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedCharVarchar()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CharVarchar1_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.CharVarchar1).IsEqualTo(' ');
        await Assert.That(held.Single(x => x.Id == 2).CharVarchar1).IsEqualTo('z');

        await Assert
            .That((await session.SameCharVarchar1('z')).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await Assert
            .That((await session.BelowCharVarchar1('z')).Select(x => x.Id))
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedCharVarchar1()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task BoolBoolean_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.BoolBoolean).IsFalse();
        await Assert.That(held.Single(x => x.Id == 2).BoolBoolean).IsTrue();

        await Assert
            .That((await session.SameBoolBoolean(true)).Select(x => x.Id))
            .IsEquivalentTo([2]);
    }

    [Test]
    public async Task DatetimeTimestamptz_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert
            .That(row.DatetimeTimestamptz)
            .IsEqualTo(new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        await Assert
            .That(held.Single(x => x.Id == 2).DatetimeTimestamptz)
            .IsEqualTo(new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc));

        await Assert
            .That(
                (
                    await session
                        .SameDatetimeTimestamptz(
                            new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc)
                        )
                        
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (
                    await session
                        .BelowDatetimeTimestamptz(
                            new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc)
                        )
                        
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedDatetimeTimestamptz()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task LocaldatetimeTimestamp_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.LocaldatetimeTimestamp).IsEqualTo(new DateTime(1900, 1, 1));

        await Assert
            .That(held.Single(x => x.Id == 2).LocaldatetimeTimestamp)
            .IsEqualTo(new DateTime(2100, 1, 1, 1, 2, 3));

        await Assert
            .That(
                (
                    await session
                        .SameLocaldatetimeTimestamp(new DateTime(2100, 1, 1, 1, 2, 3))
                        
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (
                    await session
                        .BelowLocaldatetimeTimestamp(new DateTime(2100, 1, 1, 1, 2, 3))
                        
                ).Select(x => x.Id)
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedLocaldatetimeTimestamp()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DateDate_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.DateDate).IsEqualTo(new DateOnly(1900, 1, 1));

        await Assert
            .That(held.Single(x => x.Id == 2).DateDate)
            .IsEqualTo(new DateOnly(2100, 12, 31));

        await Assert
            .That(
                (await session.SameDateDate(new DateOnly(2100, 12, 31))).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (await session.BelowDateDate(new DateOnly(2100, 12, 31))).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedDateDate()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TimeTime_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.TimeTime).IsEqualTo(new TimeOnly(0, 0, 1));
        await Assert.That(held.Single(x => x.Id == 2).TimeTime).IsEqualTo(new TimeOnly(23, 59, 59));

        await Assert
            .That(
                (await session.SameTimeTime(new TimeOnly(23, 59, 59))).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([2]);

        await Assert
            .That(
                (await session.BelowTimeTime(new TimeOnly(23, 59, 59))).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([1]);

        await Assert
            .That((await session.SortedTimeTime()).Select(x => x.Id))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task JsonJsonb_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.JsonJsonb).IsEqualTo("{\"a\": 1}");
        await Assert.That(held.Single(x => x.Id == 2).JsonJsonb).IsEqualTo("{\"b\": 2}");

        await Assert
            .That((await session.SameJsonJsonb("{\"b\": 2}")).Select(x => x.Id))
            .IsEquivalentTo([2]);
    }

    [Test]
    public async Task JsontextJson_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.JsontextJson).IsEqualTo("{\"a\":1}");
        await Assert.That(held.Single(x => x.Id == 2).JsontextJson).IsEqualTo("{\"b\": 2}");
    }

    [Test]
    public async Task BytesBytea_is_written_read_and_compared()
    {
        await using var harness = await FilledAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = (await session.RowOf(1)).Single();
        var held = (await session.HoldersWithRows()).Single().Rows;

        await Assert.That(row.BytesBytea).IsEquivalentTo(new byte[] { 0, 1 });

        await Assert
            .That(held.Single(x => x.Id == 2).BytesBytea)
            .IsEquivalentTo(new byte[] { 0, 255 });

        await Assert
            .That(
                (await session.SameBytesBytea(new byte[] { 0, 255 })).Select(x =>
                    x.Id
                )
            )
            .IsEquivalentTo([2]);
    }

    [Test]
    public async Task Each_type_is_kept_in_a_key_and_in_a_reference()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddKeyed(
            (short)-32768,
            (short)-32768,
            (short)-32768,
            (short)-32768,
            (byte)2,
            (byte)2,
            (byte)2,
            (byte)2,
            int.MinValue,
            int.MinValue,
            int.MinValue,
            long.MinValue,
            long.MinValue,
            -79228162514264337593543950335m,
            -9999999999999999.9999m,
            ' ',
            ' ',
            ' ',
            false,
            new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(1900, 1, 1),
            new DateOnly(1900, 1, 1),
            new TimeOnly(0, 0, 1)
        );

        await session.AddKeyed(
            (short)32767,
            (short)32767,
            (short)32767,
            (short)32767,
            (byte)255,
            (byte)255,
            (byte)255,
            (byte)255,
            int.MaxValue,
            int.MaxValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            79228162514264337593543950335m,
            9999999999999999.9999m,
            'z',
            'z',
            'z',
            true,
            new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc),
            new DateTime(2100, 1, 1, 1, 2, 3),
            new DateOnly(2100, 12, 31),
            new TimeOnly(23, 59, 59)
        );

        await session.AddReferrer(
            1,
            new KeyedKey(
                (short)32767,
                (short)32767,
                (short)32767,
                (short)32767,
                (byte)255,
                (byte)255,
                (byte)255,
                (byte)255,
                int.MaxValue,
                int.MaxValue,
                int.MaxValue,
                long.MaxValue,
                long.MaxValue,
                79228162514264337593543950335m,
                9999999999999999.9999m,
                'z',
                'z',
                'z',
                true,
                new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc),
                new DateTime(2100, 1, 1, 1, 2, 3),
                new DateOnly(2100, 12, 31),
                new TimeOnly(23, 59, 59)
            )
        );

        var found = (await session.KeyedOf(1)).Single();

        await Assert.That(found.Keyed.ShortSmallint).IsEqualTo((short)32767);
        await Assert.That(found.Keyed.ShortInteger).IsEqualTo((short)32767);
        await Assert.That(found.Keyed.ShortBigint).IsEqualTo((short)32767);
        await Assert.That(found.Keyed.ShortNumeric).IsEqualTo((short)32767);
        await Assert.That(found.Keyed.ByteSmallint).IsEqualTo((byte)255);
        await Assert.That(found.Keyed.ByteInteger).IsEqualTo((byte)255);
        await Assert.That(found.Keyed.ByteBigint).IsEqualTo((byte)255);
        await Assert.That(found.Keyed.ByteNumeric).IsEqualTo((byte)255);
        await Assert.That(found.Keyed.IntInteger).IsEqualTo(int.MaxValue);
        await Assert.That(found.Keyed.IntBigint).IsEqualTo(int.MaxValue);
        await Assert.That(found.Keyed.IntNumeric).IsEqualTo(int.MaxValue);
        await Assert.That(found.Keyed.LongBigint).IsEqualTo(long.MaxValue);
        await Assert.That(found.Keyed.LongNumeric).IsEqualTo(long.MaxValue);
        await Assert.That(found.Keyed.DecimalNumeric).IsEqualTo(79228162514264337593543950335m);
        await Assert.That(found.Keyed.DecimalNumeric204).IsEqualTo(9999999999999999.9999m);
        await Assert.That(found.Keyed.CharText).IsEqualTo('z');
        await Assert.That(found.Keyed.CharVarchar).IsEqualTo('z');
        await Assert.That(found.Keyed.CharVarchar1).IsEqualTo('z');
        await Assert.That(found.Keyed.BoolBoolean).IsTrue();

        await Assert
            .That(found.Keyed.DatetimeTimestamptz)
            .IsEqualTo(new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc));

        await Assert
            .That(found.Keyed.LocaldatetimeTimestamp)
            .IsEqualTo(new DateTime(2100, 1, 1, 1, 2, 3));

        await Assert.That(found.Keyed.DateDate).IsEqualTo(new DateOnly(2100, 12, 31));
        await Assert.That(found.Keyed.TimeTime).IsEqualTo(new TimeOnly(23, 59, 59));
    }

    private static async Task<ProviderHarness> FilledAsync()
    {
        var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddHolder(1);

        await session.AddRow(
            1,
            1,
            (short)-32768,
            (short)-32768,
            (short)-32768,
            (short)-32768,
            (byte)2,
            (byte)2,
            (byte)2,
            (byte)2,
            int.MinValue,
            int.MinValue,
            int.MinValue,
            long.MinValue,
            long.MinValue,
            -79228162514264337593543950335m,
            -9999999999999999.9999m,
            -3.4028235e38f,
            0.1f,
            0.1f,
            0.1d,
            ' ',
            ' ',
            ' ',
            false,
            new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(1900, 1, 1),
            new DateOnly(1900, 1, 1),
            new TimeOnly(0, 0, 1),
            "{\"a\": 1}",
            "{\"a\":1}",
            new byte[] { 0, 1 }
        );

        await session.AddRow(
            2,
            1,
            (short)32767,
            (short)32767,
            (short)32767,
            (short)32767,
            (byte)255,
            (byte)255,
            (byte)255,
            (byte)255,
            int.MaxValue,
            int.MaxValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            79228162514264337593543950335m,
            9999999999999999.9999m,
            3.4028235e38f,
            3.4028235e38f,
            3.4028235e38f,
            1.7976931348623157e308d,
            'z',
            'z',
            'z',
            true,
            new DateTime(2100, 1, 1, 1, 2, 3, DateTimeKind.Utc),
            new DateTime(2100, 1, 1, 1, 2, 3),
            new DateOnly(2100, 12, 31),
            new TimeOnly(23, 59, 59),
            "{\"b\": 2}",
            "{\"b\": 2}",
            new byte[] { 0, 255 }
        );

        return harness;
    }
}
