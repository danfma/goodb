using System.Data.Common;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Compare;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Which parameters a filter may compare a member with, on the two databases: the pairs the build takes answer the
/// same on both, and each pair it refuses (ORM058) fails on one of them or answers differently.
/// </summary>
public sealed class ParameterTypeConformanceTests
{
    private static readonly Guid Key = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly DateTime Midnight = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime WallMidnight = new(2024, 1, 2);

    private static readonly DateOnly Day = new(2024, 1, 2);

    // One value of each type, all of them "one" or the same day, bound as the generated code binds it.
    private static readonly (string Type, string? Column, Action<IParameterWriter> Bind)[] Types =
    [
        ("Byte", "byte_v", static x => x.Write(1, (byte)1)),
        ("Short", "short_v", static x => x.Write(1, (short)1)),
        ("Int", "int_v", static x => x.Write(1, 1)),
        ("Long", "long_v", static x => x.Write(1, 1L)),
        ("Float", "float_v", static x => x.Write(1, 1f)),
        ("Double", "double_v", static x => x.Write(1, 1d)),
        ("Decimal", "decimal_v", static x => x.Write(1, 1m)),
        ("Bool", "bool_v", static x => x.Write(1, true)),
        ("String", "string_v", static x => x.Write(1, "1")),
        ("Char", "char_v", static x => x.Write(1, '1')),
        ("Uuid", "uuid_v", static x => x.Write(1, Key)),
        ("DateTime", "instant_v", static x => x.Write(1, Midnight)),
        ("LocalDateTime", "wall_v", static x => x.Write(1, WallClockDateTime.From(WallMidnight))),
        ("Date", "date_v", static x => x.Write(1, Day)),
        ("Time", "time_v", static x => x.Write(1, TimeOnly.MinValue)),
        ("Json", "json_v", static x => x.Write(1, "1")),
        ("JsonText", null, static x => x.Write(1, "1")),
    ];

    [Test]
    public async Task A_filter_takes_a_parameter_of_a_type_that_compares()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await AddSample(session);

            (string Unit, IAsyncEnumerable<Sample> Rows)[] units =
            [
                ("byte_by_short", session.ByteByShort((short)1)),
                ("byte_by_int", session.ByteByInt(1)),
                ("byte_by_long", session.ByteByLong(1L)),
                ("byte_by_float", session.ByteByFloat(1f)),
                ("byte_by_double", session.ByteByDouble(1d)),
                ("byte_by_decimal", session.ByteByDecimal(1m)),
                ("short_by_byte", session.ShortByByte((byte)1)),
                ("short_by_int", session.ShortByInt(1)),
                ("short_by_long", session.ShortByLong(1L)),
                ("short_by_float", session.ShortByFloat(1f)),
                ("short_by_double", session.ShortByDouble(1d)),
                ("short_by_decimal", session.ShortByDecimal(1m)),
                ("int_by_byte", session.IntByByte((byte)1)),
                ("int_by_short", session.IntByShort((short)1)),
                ("int_by_long", session.IntByLong(1L)),
                ("int_by_float", session.IntByFloat(1f)),
                ("int_by_double", session.IntByDouble(1d)),
                ("int_by_decimal", session.IntByDecimal(1m)),
                ("long_by_byte", session.LongByByte((byte)1)),
                ("long_by_short", session.LongByShort((short)1)),
                ("long_by_int", session.LongByInt(1)),
                ("long_by_float", session.LongByFloat(1f)),
                ("long_by_double", session.LongByDouble(1d)),
                ("long_by_decimal", session.LongByDecimal(1m)),
                ("float_by_byte", session.FloatByByte((byte)1)),
                ("float_by_short", session.FloatByShort((short)1)),
                ("float_by_int", session.FloatByInt(1)),
                ("float_by_long", session.FloatByLong(1L)),
                ("float_by_double", session.FloatByDouble(1d)),
                ("double_by_byte", session.DoubleByByte((byte)1)),
                ("double_by_short", session.DoubleByShort((short)1)),
                ("double_by_int", session.DoubleByInt(1)),
                ("double_by_long", session.DoubleByLong(1L)),
                ("double_by_float", session.DoubleByFloat(1f)),
                ("decimal_by_byte", session.DecimalByByte((byte)1)),
                ("decimal_by_short", session.DecimalByShort((short)1)),
                ("decimal_by_int", session.DecimalByInt(1)),
                ("decimal_by_long", session.DecimalByLong(1L)),
                ("string_by_char", session.StringByChar('1')),
                ("string_by_json", session.StringByJson("1")),
                ("string_by_json_text", session.StringByJsonText("1")),
                ("char_by_string", session.CharByString("1")),
                ("char_by_json", session.CharByJson("1")),
                ("char_by_json_text", session.CharByJsonText("1")),
                ("json_by_string", session.JsonByString("1")),
                ("json_by_json_text", session.JsonByJsonText("1")),
            ];

            var missed = new List<string>();

            foreach (var (unit, rows) in units)
            {
                if ((await rows.ToListAsync()).Count != 1)
                {
                    missed.Add(unit);
                }
            }

            missed.Add($"updated {await session.RaiseByLong(1L, 2)}");

            return missed;
        });

        await Assert.That(postgres).IsEquivalentTo(["updated 1"]);
        await Assert.That(sqlite).IsEquivalentTo(["updated 1"]);
    }

    [Test]
    public async Task Each_refused_pair_fails_or_disagrees_on_one_of_the_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var seed = await harness.Factory.OpenSessionAsync();
            await AddSample(seed);

            var table = seed.Dialect == DialectId.Sqlite ? "\"compare.sample\"" : "compare.sample";
            var parameter = seed.Dialect == DialectId.Sqlite ? "@p1" : "$1";
            var answers = new List<string>();

            foreach (var member in Types.Where(x => x.Column is not null))
            {
                foreach (var other in Types.Where(x => IsRefused(member.Type, x.Type)))
                {
                    var sql = $"SELECT \"id\" FROM {table} WHERE \"{member.Column}\" = {parameter}";

                    var answer = await Answer(harness, new PreparedStatement(sql, other.Bind));
                    answers.Add($"{member.Type} == {other.Type}: {answer}");
                }
            }

            return answers;
        });

        var agreed = postgres
            .Zip(sqlite)
            .Where(x =>
                x.First == x.Second && !x.First.EndsWith("failed", StringComparison.Ordinal)
            );

        await Assert.That(agreed).IsEmpty();
        await Assert.That(postgres.Count).IsGreaterThan(200);
    }

    // What the build refuses for the sake of the databases: everything but the type itself, two numbers, and two
    // texts, a document being one as a parameter and, for a Json member, a String. A DateTime with a LocalDateTime is
    // ORM048, not this. A Decimal with a Float or a Double is refused too, as C# does not compare them: both databases
    // would answer it, so it is not asked here.
    private static bool IsRefused(string member, string parameter)
    {
        string[] numbers = ["Byte", "Short", "Int", "Long", "Float", "Double", "Decimal"];
        string[] texts = ["String", "Char", "Json", "JsonText"];

        var compares =
            member == parameter
            || (numbers.Contains(member) && numbers.Contains(parameter))
            || (texts.Contains(member) && texts.Contains(parameter));

        var mixed =
            (member, parameter) is ("DateTime", "LocalDateTime") or ("LocalDateTime", "DateTime");

        // A character is no document, though both databases take the one digit of this sample.
        var characterAsDocument = (member, parameter) is ("Json", "Char");

        return characterAsDocument || !compares && !mixed;
    }

    private static async Task<string> Answer(ProviderHarness harness, PreparedStatement statement)
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        try
        {
            var query = new CompiledQuery<int>(statement, static x => x.GetValue<int>(0));
            var rows = await session.QueryAsync(query).ToListAsync();

            return $"{rows.Count} rows";
        }
        catch (DbException)
        {
            return "failed";
        }
    }

    private static async Task AddSample(ISession session) =>
        await session.AddSample(
            1,
            (byte)1,
            (short)1,
            1,
            1L,
            1f,
            1d,
            1m,
            true,
            "1",
            '1',
            Key,
            Midnight,
            WallMidnight,
            Day,
            TimeOnly.MinValue,
            "1"
        );
}
