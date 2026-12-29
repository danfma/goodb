using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests.Schema.SizedTypes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079: a filter over each line of the table of column types is answered by the index of the column.</summary>
public sealed class ColumnTypeIndexConformanceTests
{
    // Every column of the table that is compared; 'json' has no equality.
    private const string Indexes = """
        DO $$ DECLARE c record; BEGIN
          FOR c IN SELECT column_name AS name FROM information_schema.columns
            WHERE table_schema = 'sized_types' AND table_name = 'sized_rows' AND column_name NOT IN ('id', 'jsontext_json')
          LOOP EXECUTE format('CREATE INDEX %I ON sized_types.sized_rows (%I)', 'by_' || c.name, c.name); END LOOP;
        END $$;
        """;

    [Test]
    [NotInParallel("explaining-postgres")]
    public async Task A_filter_over_each_column_type_uses_the_index_of_the_column()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await harness.ExecuteAsync(Indexes);
        await harness.PlanWithIndexesAsync();

        await using var session = await harness.Factory.OpenSessionAsync();
        var instant = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var local = DateTime.SpecifyKind(instant, DateTimeKind.Unspecified);

        await session.SameShortSmallint(1);
        await session.SameShortInteger(1);
        await session.SameShortBigint(1);
        await session.SameShortNumeric(1);
        await session.SameByteSmallint(1);
        await session.SameByteInteger(1);
        await session.SameByteBigint(1);
        await session.SameByteNumeric(1);
        await session.SameIntInteger(1);
        await session.SameIntBigint(1);
        await session.SameIntNumeric(1);
        await session.SameLongBigint(1);
        await session.SameLongNumeric(1);
        await session.SameDecimalNumeric(1.5m);
        await session.SameDecimalNumeric204(1.5m);
        await session.SameFloatReal(1.5f);
        await session.SameFloatFloat4(1.5f);
        await session.SameFloatFloat8(1.5f);
        await session.SameDoubleFloat8(1.5);
        await session.SameCharText('a');
        await session.SameCharVarchar('a');
        await session.SameCharVarchar1('a');
        await session.SameBoolBoolean(true);
        await session.SameDatetimeTimestamptz(instant);
        await session.SameLocaldatetimeTimestamp(local);
        await session.SameDateDate(new DateOnly(2026, 1, 2));
        await session.SameTimeTime(new TimeOnly(3, 4));
        await session.SameJsonJsonb("{}");
        await session.SameBytesBytea([1]);

        var log = await harness.ServerLogWithAsync("by_bytes_bytea");

        var used = Regex
            .Matches(log, @"\b(?:using|Index Scan on) (by_\w+)")
            .Select(x => x.Groups[1].Value)
            .ToHashSet();

        await Assert.That(used).Count().IsEqualTo(29);
    }
}
