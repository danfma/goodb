using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.JsonValues;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

public sealed record JsonOrderSummary(int Id, string? City, decimal Total);

/// <summary>
/// Feature 089: proves that PostgreSQL and SQLite give the exact same answer for the same table of JSON documents
/// across all nine supported types, edge-case keys, duplicate keys, numeric limits, queries, and mutations.
/// </summary>
public sealed class JsonValueConformanceTests
{
    private static readonly (int Id, string Label, string? Payload)[] SharedDocuments =
    [
        (1, "sql-null", null),
        (2, "missing-key", """{"other": 1}"""),
        (3, "json-null", """{"v": null}"""),
        (4, "root-array", """[10, 20]"""),
        (5, "root-string", "\"hello\""),
        (6, "root-number", """42"""),
        (7, "root-bool", """true"""),
        (8, "string-plain", """{"v": "hello"}"""),
        (9, "string-empty", """{"v": ""}"""),
        (10, "string-number", """{"v": "12"}"""),
        (11, "string-bool", """{"v": "true"}"""),
        (12, "bool-true", """{"v": true}"""),
        (13, "bool-false", """{"v": false}"""),
        (14, "object-val", """{"v": {"nested": 1}}"""),
        (15, "array-val", """{"v": [1, 2]}"""),
        (16, "int-zero", """{"v": 0}"""),
        (17, "int-neg-zero", """{"v": -0.0}"""),
        (18, "int-one", """{"v": 1}"""),
        (19, "int-one-point-zero", """{"v": 1.0}"""),
        (20, "int-one-e2", """{"v": 1e2}"""),
        (21, "int-one-point-five-e1", """{"v": 1.5e1}"""),
        (22, "frac-one-point-five", """{"v": 1.5}"""),
        (23, "byte-max", """{"v": 255}"""),
        (24, "byte-overflow", """{"v": 256}"""),
        (25, "byte-negative", """{"v": -1}"""),
        (26, "short-min", """{"v": -32768}"""),
        (27, "short-max", """{"v": 32767}"""),
        (28, "short-overflow", """{"v": 32768}"""),
        (29, "int-min", """{"v": -2147483648}"""),
        (30, "int-max", """{"v": 2147483647}"""),
        (31, "int-overflow", """{"v": 2147483648}"""),
        (32, "long-min", """{"v": -9223372036854775808}"""),
        (33, "long-max", """{"v": 9223372036854775807}"""),
        (34, "long-overflow", """{"v": 9223372036854775808}"""),
        (35, "decimal-many-digits", """{"v": 12345678901234567890.123456}"""),
        (36, "decimal-max", """{"v": 79228162514264337593543950335}"""),
        (37, "decimal-min", """{"v": -79228162514264337593543950335}"""),
        (38, "decimal-max-plus-1", """{"v": 79228162514264337593543950336}"""),
        (39, "decimal-29-digits-scale-28", """{"v": 7.9228162514264337593543950335}"""),
        (40, "decimal-1e-28", """{"v": 1e-28}"""),
        (41, "decimal-1e-29-too-fine", """{"v": 1e-29}"""),
        (42, "decimal-35-digits-too-fine", """{"v": 0.12345678901234567890123456789012345}"""),
        (43, "decimal-30-trailing-zeros", """{"v": 1.000000000000000000000000000000}"""),
        (44, "float-max", """{"v": 3.4028235e38}"""),
        (45, "float-overflow", """{"v": 1e39}"""),
        (46, "float-epsilon", """{"v": 1e-45}"""),
        (47, "float-underflow", """{"v": 1e-50}"""),
        (48, "double-max", """{"v": 1.7976931348623157e308}"""),
        (49, "double-overflow", """{"v": 1e309}"""),
        (50, "double-epsilon", """{"v": 5e-324}"""),
        (51, "double-underflow", """{"v": 1e-400}"""),
        (52, "huge-exponent", """{"v": 1e10000}"""),
        (53, "zero-huge-exponent", """{"v": 0e10000}"""),
        (
            54,
            "float-subnormal-half-below",
            """{"v": 7.00649232162408535461864791644958065640130970938255e-46}"""
        ),
        (
            55,
            "double-subnormal-half-below",
            """{"v": 2.47032822920623272088284396434110686182529901307161e-324}"""
        ),
        (
            56,
            "double-overflow-half-above",
            """{"v": 1.79769313486231580793728971405303415079934132710039e+308}"""
        ),
    ];

    [Test]
    public async Task PostgreSQL_and_SQLite_return_identical_answers_for_every_document_and_type()
    {
        var pg = await RunSharedTableAsync("postgres");
        var sq = await RunSharedTableAsync("sqlite");

        await Assert.That(pg.Count).IsEqualTo(SharedDocuments.Length);
        await Assert.That(sq.Count).IsEqualTo(SharedDocuments.Length);

        for (var i = 0; i < SharedDocuments.Length; i++)
        {
            await Assert.That(sq[i]).IsEqualTo(pg[i]);
        }

        var byLabel = pg.ToDictionary(x => x.Label);

        // No coercions: "12" is String only, 1 is numbers only, true is Bool only.
        await Assert.That(byLabel["string-number"].AsString).IsEqualTo("12");
        await Assert.That(byLabel["string-number"].AsInt).IsNull();
        await Assert.That(byLabel["string-number"].AsDecimal).IsNull();
        await Assert.That(byLabel["int-one"].AsString).IsNull();
        await Assert.That(byLabel["int-one"].AsBool).IsNull();
        await Assert.That(byLabel["bool-true"].AsBool).IsTrue();
        await Assert.That(byLabel["bool-true"].AsInt).IsNull();
        await Assert.That(byLabel["bool-true"].AsDecimal).IsNull();
        await Assert.That(byLabel["bool-true"].AsDouble).IsNull();
        await Assert.That(byLabel["bool-true"].AsString).IsNull();

        // 1, 1.0, 1e2, 1.5e1, -0.0, 0e10000, 1.5
        await Assert.That(byLabel["int-one"].AsInt).IsEqualTo(1);
        await Assert.That(byLabel["int-one-point-zero"].AsInt).IsEqualTo(1);
        await Assert.That(byLabel["int-one-point-zero"].AsDecimal).IsEqualTo(1m);
        await Assert.That(byLabel["int-one-e2"].AsByte).IsEqualTo((byte)100);
        await Assert.That(byLabel["int-one-e2"].AsInt).IsEqualTo(100);
        await Assert.That(byLabel["int-one-e2"].AsDecimal).IsEqualTo(100m);
        await Assert.That(byLabel["int-one-point-five-e1"].AsInt).IsEqualTo(15);
        await Assert.That(byLabel["frac-one-point-five"].AsInt).IsNull();
        await Assert.That(byLabel["frac-one-point-five"].AsDouble).IsEqualTo(1.5d);
        await Assert.That(byLabel["frac-one-point-five"].AsDecimal).IsEqualTo(1.5m);
        await Assert.That(byLabel["int-neg-zero"].AsInt).IsEqualTo(0);
        await Assert.That(byLabel["zero-huge-exponent"].AsInt).IsEqualTo(0);
        await Assert.That(byLabel["zero-huge-exponent"].AsDecimal).IsEqualTo(0m);

        // Ranges and precision
        await Assert.That(byLabel["byte-max"].AsByte).IsEqualTo(byte.MaxValue);
        await Assert.That(byLabel["byte-overflow"].AsByte).IsNull();
        await Assert.That(byLabel["byte-overflow"].AsShort).IsEqualTo((short)256);
        await Assert.That(byLabel["byte-negative"].AsByte).IsNull();
        await Assert.That(byLabel["short-min"].AsShort).IsEqualTo(short.MinValue);
        await Assert.That(byLabel["short-max"].AsShort).IsEqualTo(short.MaxValue);
        await Assert.That(byLabel["short-overflow"].AsShort).IsNull();
        await Assert.That(byLabel["int-min"].AsInt).IsEqualTo(int.MinValue);
        await Assert.That(byLabel["int-max"].AsInt).IsEqualTo(int.MaxValue);
        await Assert.That(byLabel["int-overflow"].AsInt).IsNull();
        await Assert.That(byLabel["long-min"].AsLong).IsEqualTo(long.MinValue);
        await Assert.That(byLabel["long-max"].AsLong).IsEqualTo(long.MaxValue);
        await Assert.That(byLabel["long-overflow"].AsLong).IsNull();

        await Assert
            .That(byLabel["decimal-many-digits"].AsDecimal)
            .IsEqualTo(12345678901234567890.123456m);

        await Assert.That(byLabel["decimal-max"].AsDecimal).IsEqualTo(decimal.MaxValue);
        await Assert.That(byLabel["decimal-min"].AsDecimal).IsEqualTo(decimal.MinValue);
        await Assert.That(byLabel["decimal-max-plus-1"].AsDecimal).IsNull();

        await Assert
            .That(byLabel["decimal-29-digits-scale-28"].AsDecimal)
            .IsEqualTo(7.9228162514264337593543950335m);

        await Assert
            .That(byLabel["decimal-1e-28"].AsDecimal)
            .IsEqualTo(0.0000000000000000000000000001m);

        await Assert.That(byLabel["decimal-1e-29-too-fine"].AsDecimal).IsNull();
        await Assert.That(byLabel["decimal-35-digits-too-fine"].AsDecimal).IsNull();
        await Assert.That(byLabel["decimal-30-trailing-zeros"].AsDecimal).IsEqualTo(1m);
        await Assert.That(byLabel["float-max"].AsFloat).IsEqualTo(float.MaxValue);
        await Assert.That(byLabel["float-overflow"].AsFloat).IsNull();
        await Assert.That(byLabel["float-overflow"].AsDouble).IsEqualTo(1e39d);
        await Assert.That(byLabel["float-epsilon"].AsFloat).IsEqualTo(float.Epsilon);
        await Assert.That(byLabel["float-underflow"].AsFloat).IsNull();
        await Assert.That(byLabel["double-max"].AsDouble).IsEqualTo(double.MaxValue);
        await Assert.That(byLabel["double-overflow"].AsDouble).IsNull();
        await Assert.That(byLabel["double-epsilon"].AsDouble).IsEqualTo(double.Epsilon);
        await Assert.That(byLabel["double-underflow"].AsDouble).IsNull();
        await Assert.That(byLabel["huge-exponent"].AsDouble).IsNull();
        await Assert.That(byLabel["huge-exponent"].AsDecimal).IsNull();
        await Assert.That(byLabel["float-subnormal-half-below"].AsFloat).IsNull();
        await Assert.That(byLabel["double-subnormal-half-below"].AsDouble).IsNull();
        await Assert.That(byLabel["double-overflow-half-above"].AsDouble).IsNull();
    }

    [Test]
    public async Task Special_keys_numeric_keys_and_duplicate_keys_agree_across_databases()
    {
        var pg = await RunSpecialKeysAsync("postgres");
        var sq = await RunSpecialKeysAsync("sqlite");

        await Assert.That(sq.Count).IsEqualTo(pg.Count);

        for (var i = 0; i < pg.Count; i++)
        {
            await Assert.That(sq[i]).IsEqualTo(pg[i]);
        }

        // Row 1: all special keys and duplicate keys (last occurrence wins).
        var special = pg[0];
        await Assert.That(special.DoubleQuote).IsEqualTo("dq");
        await Assert.That(special.SingleQuote).IsEqualTo("sq");
        await Assert.That(special.Backslash).IsEqualTo("bs");
        await Assert.That(special.Dotted).IsEqualTo("dot");
        await Assert.That(special.Dollar).IsEqualTo(99.95m);
        await Assert.That(special.Bracketed).IsEqualTo("br");
        await Assert.That(special.UnicodeLatin).IsEqualTo("coffee");
        await Assert.That(special.UnicodeCjk).IsEqualTo("jp");
        await Assert.That(special.UnicodeEmoji).IsEqualTo("rocket");
        await Assert.That(special.EmptyKey).IsEqualTo("blank");
        await Assert.That(special.NumericKey).IsEqualTo("obj-zero");
        await Assert.That(special.LineFeed).IsEqualTo("lf");
        await Assert.That(special.CarriageReturn).IsEqualTo("cr");
        await Assert.That(special.NestedCity).IsEqualTo("Recife");
        await Assert.That(special.DupScalar).IsEqualTo(2);
        await Assert.That(special.DupOldChild).IsNull();
        await Assert.That(special.DupNewChild).IsEqualTo(20);

        // Row 2: array root with ["0"] MUST return null (never index array!).
        await Assert.That(pg[1].NumericKey).IsNull();
        await Assert.That(pg[1].NestedCity).IsNull();

        // Row 3: intermediate value is not an object ("customer": "not-an-object").
        await Assert.That(pg[2].NestedCity).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Queries_ordering_joins_references_let_into_and_mutations_work_end_to_end(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJsonCustomer("C1", "Ada");
        await session.AddJsonCustomer("C2", "Grace");

        await session.AddJsonEvent(
            1,
            "o1",
            """{"customer": {"city": "Recife", "code": "C1"}, "total": 100.50, "v": 10, "version": 1, "kind": "keep"}""",
            "init"
        );

        await session.AddJsonEvent(
            2,
            "o2",
            """{"customer": {"city": "Recife", "code": "C2"}, "total": 20.25, "v": 2, "version": 2, "kind": "keep"}""",
            "init"
        );

        await session.AddJsonEvent(
            3,
            "o3",
            """{"customer": {"city": "Curitiba", "code": "MISSING"}, "total": 5, "v": 100, "version": 1, "kind": "keep"}""",
            "init"
        );

        await session.AddJsonEvent(4, "o4", """{"v": "  hi  ", "kind": "drop"}""", "init");
        await session.AddJsonEvent(5, "o5", null, "init");

        await session.AddJsonChild(10, 1, 3);
        await session.AddJsonChild(11, 2, null);

        // Filter & project
        var recife = await session.OrdersOf("Recife");

        await Assert
            .That(recife.Select(x => (x.Id, x.Total)))
            .IsEquivalentTo([(1, (decimal?)100.50m), (2, 20.25m)]);

        // Let binding
        var withLet = await session.OrdersWithLet("Recife");

        await Assert
            .That(withLet.Select(x => (x.Id, x.City, x.Fallback, x.Total)))
            .IsEquivalentTo([
                (1, (string?)"Recife", "Recife", 100.50m),
                (2, "Recife", "Recife", 20.25m),
            ]);

        // Numeric decimal ordering (2 < 10 < 100, NULLs first asc / last desc)
        var asc = await session.OrdersByDecimalOrder();

        await Assert
            .That(asc.Select(x => (x.Id, x.Value)))
            .IsEquivalentTo(
                [(4, (decimal?)null), (5, null), (2, 2m), (1, 10m), (3, 100m)],
                CollectionOrdering.Matching
            );

        var desc = await session.OrdersByDecimalDesc();

        await Assert
            .That(desc.Select(x => (x.Id, x.Value)))
            .IsEquivalentTo(
                [(3, 100m), (1, 10m), (2, 2m), (4, (decimal?)null), (5, null)],
                CollectionOrdering.Matching
            );

        // is null / is not null / in / Trim
        var hasInt = await session.OrdersNullAndNotNull();
        await Assert.That(hasInt.Select(x => x.Id)).IsEquivalentTo([1, 2, 3]);

        var missingInt = await session.OrdersMissingInt();
        await Assert.That(missingInt.Select(x => x.Id)).IsEquivalentTo([4, 5]);

        var inAndTrim = await session.OrdersInAndLike("hi");
        await Assert.That(inAndTrim.Select(x => x.Id)).IsEquivalentTo([3, 4]);

        // distinct
        var cities = await session.DistinctCities();

        await Assert
            .That(cities.Select(x => x.City))
            .IsEquivalentTo([(string?)"Curitiba", "Recife"], CollectionOrdering.Matching);

        // Through required & optional references
        var refs = await session.ThroughReferences();

        await Assert
            .That(refs.Select(x => (x.Id, x.EvCity, x.OptCity)))
            .IsEquivalentTo([(10, (string?)"Recife", (string?)"Curitiba"), (11, "Recife", null)]);

        // Join & left join
        var joined = await session.JoinedCustomers();

        await Assert
            .That(joined.Select(x => (x.EventId, x.CustomerName, x.Total)))
            .IsEquivalentTo([(1, "Ada", (decimal?)100.50m), (2, "Grace", 20.25m)]);

        var leftJoined = await session.LeftJoinedCustomers();

        await Assert
            .That(leftJoined.Select(x => (x.EventId, x.CustomerName)))
            .IsEquivalentTo([
                (1, "Ada"),
                (2, "Grace"),
                (3, (string?)null),
                (4, (string?)null),
                (5, (string?)null),
            ]);

        // Select into user record
        var summaries = await session.OrdersIntoRecord();

        await Assert
            .That(summaries)
            .IsEquivalentTo([
                new JsonOrderSummary(1, "Recife", 100.50m),
                new JsonOrderSummary(2, "Recife", 20.25m),
                new JsonOrderSummary(3, "Curitiba", 5m),
                new JsonOrderSummary(4, null, 0m),
                new JsonOrderSummary(5, null, 0m),
            ]);

        // Update where + set
        var updated = await session.BackfillCityAndTotal(20m, "fallback");
        await Assert.That(updated).IsEqualTo(2);
        var e1 = await session.GetAsync(new JsonEventKey(1));
        await Assert.That(e1!.City).IsEqualTo("Recife");
        await Assert.That(e1.Total).IsEqualTo(100.50m);
        await Assert.That(e1.RequiredCity).IsEqualTo("Recife");

        // Delete where
        var deleted = await session.DeleteByKind("drop");
        await Assert.That(deleted).IsEqualTo(1);
        await Assert.That(await session.GetAsync(new JsonEventKey(4))).IsNull();

        // Insert from Json parameter
        await session.InsertFromJsonParam(
            6,
            "from-param",
            """{"customer": {"city": "Olinda"}, "total": 42.5}"""
        );

        var e6 = await session.GetAsync(new JsonEventKey(6));
        await Assert.That(e6!.City).IsEqualTo("Olinda");
        await Assert.That(e6.Total).IsEqualTo(42.5m);
        await Assert.That(e6.RequiredCity).IsEqualTo("Olinda");

        // Insert from list of records with Json member
        await session.InsertFromJsonList([
            new IncomingJsonEvent(7, "list-1", """{"customer": {"city": "Salvador"}}"""),
            new IncomingJsonEvent(8, "list-2", """{"customer": {}}"""),
        ]);

        var e7 = await session.GetAsync(new JsonEventKey(7));
        var e8 = await session.GetAsync(new JsonEventKey(8));
        await Assert.That(e7!.City).IsEqualTo("Salvador");
        await Assert.That(e7.RequiredCity).IsEqualTo("Salvador");
        await Assert.That(e8!.City).IsNull();
        await Assert.That(e8.RequiredCity).IsEqualTo("unknown");

        // Conditional upsert checking JSON version
        var stale = await session.UpsertIfNewer(
            1,
            "o1",
            """{"customer": {"city": "Stale"}, "version": 1}""",
            1
        );

        await Assert.That(stale).IsEqualTo(0);
        await Assert.That((await session.GetAsync(new JsonEventKey(1)))!.City).IsEqualTo("Recife");

        var newer = await session.UpsertIfNewer(
            1,
            "o1",
            """{"customer": {"city": "Updated"}, "version": 2}""",
            2
        );

        await Assert.That(newer).IsEqualTo(1);
        await Assert.That((await session.GetAsync(new JsonEventKey(1)))!.City).IsEqualTo("Updated");
    }

    [Test]
    public async Task SQLite_returns_null_without_failing_on_malformed_json_written_by_another_tool()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await harness.ExecuteAsync(
            "INSERT INTO \"json_values.json_event\" (\"id\", \"label\", \"payload\", \"required_city\") "
                + "VALUES (1, 'bad', '{not valid json', 'x')"
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        var rows = await session.ReadAllTypes();

        await Assert.That(rows.Single().AsString).IsNull();
        await Assert.That(rows.Single().AsInt).IsNull();
        await Assert.That(rows.Single().AsDecimal).IsNull();
    }

    [Test]
    public async Task SQLite_returns_null_for_long_min_value_exponent_without_wrapping_scale()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJsonEvent(1, "min-long-exp", """{"v": 1e-9223372036854775808}""", "x");
        var row = (await session.ReadAllTypes()).Single();

        await Assert.That(row.AsDecimal).IsNull();
        await Assert.That(row.AsDouble).IsNull();
        await Assert.That(row.AsFloat).IsNull();
        await Assert.That(row.AsLong).IsNull();
        await Assert.That(row.AsInt).IsNull();
    }

    // PostgreSQL stores none of the documents of the tests below, so SQLite alone answers for them.
    [Test]
    public async Task SQLite_reads_a_lone_surrogate_as_a_missing_value()
    {
        var row = await ReadStoredAsync("""'{"v": "\ud800"}'""");

        await Assert.That(row.AsString).IsNull();
    }

    [Test]
    public async Task SQLite_reads_the_last_of_a_key_past_one_that_is_a_lone_surrogate()
    {
        var row = await ReadStoredAsync("""'{"v": "first", "v": "last", "\ud800": 1}'""");

        await Assert.That(row.AsString).IsEqualTo("last");
    }

    [Test]
    public async Task SQLite_reads_a_nested_path_past_keys_that_are_lone_surrogates()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await InsertStoredAsync(
            harness,
            """'{"customer": {"city": "Recife", "\udc00": 2}, "\ud800": 1}'"""
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        var row = (await session.ReadSpecialKeys()).Single();

        await Assert.That(row.NestedCity).IsEqualTo("Recife");
    }

    // {"v": "<FF>"}
    [Test]
    public async Task SQLite_reads_a_text_that_is_not_utf_8_as_a_missing_value()
    {
        var row = await ReadStoredAsync("CAST(X'7B2276223A22FF227D' AS TEXT)");

        await Assert.That(row.AsString).IsNull();
    }

    // {"v": "ok", "<FF>": 1}
    [Test]
    public async Task SQLite_reads_past_a_key_that_is_not_utf_8()
    {
        var row = await ReadStoredAsync("CAST(X'7B2276223A226F6B222C22FF223A317D' AS TEXT)");

        await Assert.That(row.AsString).IsEqualTo("ok");
    }

    [Test]
    public async Task SQLite_reads_the_whole_of_a_text_with_the_character_zero()
    {
        var row = await ReadStoredAsync("""'{"v": "a\u0000b"}'""");

        await Assert.That(row.AsString).IsEqualTo("a\0b");
    }

    [Test]
    public async Task SQLite_reads_an_empty_text_as_a_text()
    {
        var row = await ReadStoredAsync("""'{"v": ""}'""");

        await Assert.That(row.AsString).IsEqualTo(string.Empty);
    }

    private static async Task<ReadAllTypesResult> ReadStoredAsync(string payload)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await InsertStoredAsync(harness, payload);
        await using var session = await harness.Factory.OpenSessionAsync();

        return (await session.ReadAllTypes()).Single();
    }

    // As SQL, so that what is stored is what another tool may have written.
    private static Task InsertStoredAsync(ProviderHarness harness, string payload) =>
        harness.ExecuteAsync(
            "INSERT INTO \"json_values.json_event\" (\"id\", \"label\", \"payload\", \"required_city\") "
                + $"VALUES (1, 'stored', {payload}, 'x')"
        );

    private static async Task<IReadOnlyList<ReadAllTypesResult>> RunSharedTableAsync(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        foreach (var (id, label, payload) in SharedDocuments)
        {
            await session.AddJsonEvent(id, label, payload, "x");
        }

        return await session.ReadAllTypes();
    }

    private static async Task<IReadOnlyList<ReadSpecialKeysResult>> RunSpecialKeysAsync(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddJsonEvent(
            1,
            "special",
            """{"a\"b":"dq","a'b":"sq","a\\b":"bs","a.b":"dot","$price":99.95,"a[0]":"br","café":"coffee","日本語":"jp","🚀":"rocket","":"blank","0":"obj-zero","a\nb":"lf","a\rb":"cr","customer":{"city":"Recife"},"dup":1,"dup":2,"nested":{"a":10},"nested":{"b":20}}""",
            "x"
        );

        await session.AddJsonEvent(2, "array", """["arr-zero"]""", "x");
        await session.AddJsonEvent(3, "non-object-step", """{"customer":"not-an-object"}""", "x");

        return await session.ReadSpecialKeys();
    }
}
