using Goodb.SourceGeneration.Schema;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A <c>jsonb</c> keeps a number as a <c>numeric</c>, which has limits that JSON has not. The build refuses a text for a
/// <c>Json</c> exactly where the database does, and takes any number for a <c>JsonText</c> (033).
/// </summary>
public sealed class JsonNumberLimitConformanceTests
{
    [Test]
    public async Task The_build_refuses_for_a_Json_what_jsonb_refuses()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        var found = new List<string>();
        var expected = new List<string>();

        foreach (var (name, text, isHeld) in Cases())
        {
            var database = await Takes(harness, text, "jsonb");
            var build = JsonDocumentText.IsValid(text, "Json");

            found.Add($"{name}: database {database}, build {build}");
            expected.Add($"{name}: database {isHeld}, build {isHeld}");
        }

        await Assert.That(string.Join('\n', found)).IsEqualTo(string.Join('\n', expected));
    }

    [Test]
    public async Task A_JsonText_keeps_any_of_those_numbers()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        var refused = new List<string>();

        foreach (var (name, text, _) in Cases())
        {
            if (!await Takes(harness, text, "json") || !JsonDocumentText.IsValid(text, "JsonText"))
            {
                refused.Add(name);
            }
        }

        await Assert.That(refused).IsEmpty();
    }

    // Both sides of each limit: digits before the point, digits after it, and the exponent itself.
    private static (string Name, string Text, bool IsHeld)[] Cases() =>
        [
            ("1e131071", "1e131071", true),
            ("1e131072", "1e131072", false),
            ("-1e131072", "-1e131072", false),
            ("1E+131072", "1E+131072", false),
            ("12e131071", "12e131071", false),
            ("100e131070", "100e131070", false),
            ("0.1e131072", "0.1e131072", true),
            ("0.1e131073", "0.1e131073", false),
            ("0.000001e131077", "0.000001e131077", true),
            ("0.000001e131078", "0.000001e131078", false),
            ("exponent with leading zeros", "1e000000000000000000000131071", true),
            ("131072 digits", Repeated('9', 131072), true),
            ("131073 digits", "1" + Repeated('0', 131072), false),
            ("131073 digits, e-1", "1" + Repeated('0', 131072) + "e-1", true),
            ("1e-16383", "1e-16383", true),
            ("1e-16384", "1e-16384", false),
            ("1.5e-16382", "1.5e-16382", true),
            ("1.5e-16383", "1.5e-16383", false),
            ("100e-16383", "100e-16383", true),
            ("10e-16384", "10e-16384", false),
            ("16383 decimals", "0." + Repeated('1', 16383), true),
            ("16384 decimals", "0." + Repeated('1', 16384), false),
            ("16383 zero decimals", "1." + Repeated('0', 16383), true),
            ("16384 zero decimals", "1." + Repeated('0', 16384), false),
            ("16384 decimals, e1", "0." + Repeated('1', 16384) + "e1", true),
            ("16385 decimals, e1", "0." + Repeated('1', 16385) + "e1", false),
            ("zero with 16383 decimals", "0." + Repeated('0', 16383), true),
            ("zero with 16384 decimals", "0." + Repeated('0', 16384), false),
            ("0e-16383", "0e-16383", true),
            ("0e-16384", "0e-16384", false),
            ("-0.0e-16383", "-0.0e-16383", false),
            ("0e1000000", "0e1000000", true),
            ("0.000e131080", "0.000e131080", true),
            ("0e1073741823", "0e1073741823", true),
            ("0e1073741824", "0e1073741824", false),
            ("0e99999999999", "0e99999999999", false),
            ("1e-99999999999", "1e-99999999999", false),
            ("exponent beyond a long", "0e99999999999999999999999999", false),
            ("inside an array and an object", """[1, {"a": 1e131072}]""", false),
            ("under a name written again", """{"a": 1e131072, "a": 1}""", false),
            ("a text that reads as one", "\"1e131072\"", true),
        ];

    private static string Repeated(char digit, int count) => new(digit, count);

    private static async Task<bool> Takes(ProviderHarness harness, string text, string type)
    {
        try
        {
            await harness.ExecuteAsync($"SELECT '{text}'::{type}");

            return true;
        }
        catch (PostgresException failure) when (failure.SqlState == "22003")
        {
            return false;
        }
    }
}
