using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 100: <c>name: Type = value</c>, what a parameter is when the caller leaves it out.</summary>
public sealed class ParameterDefaultTests
{
    [Test]
    [Arguments("p: String? = null", "string? p = default,")]
    [Arguments("p: Int? = null", "int? p = default,")]
    [Arguments("p: List<Int>? = null", "IReadOnlyList<int>? p = default,")]
    [Arguments("p: Int = 20", "int p = 20,")]
    [Arguments("p: Int = -20", "int p = -20,")]
    [Arguments("p: Int? = 20", "int? p = 20,")]
    [Arguments("p: Long = 20", "long p = 20L,")]
    [Arguments("p: Byte = 255", "byte p = (byte)255,")]
    [Arguments("p: Short = -1", "short p = (short)-1,")]
    [Arguments("p: Decimal = 1.50", "decimal p = 1.50m,")]
    [Arguments("p: Double = 1.5", "double p = 1.5d,")]
    [Arguments("p: Float = 1.5", "float p = 1.5f,")]
    [Arguments("p: Bool = true", "bool p = true,")]
    [Arguments("p: Bool = false", "bool p = false,")]
    [Arguments("p: String = \"a\"", "string p = \"a\",")]
    [Arguments("p: Char = \"a\"", "char p = 'a',")]
    public async Task The_method_has_the_default(string parameter, string expected)
    {
        var unit = $"query q({parameter}) {{ from a in Article select a }}";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains(expected);
    }

    [Test]
    [Arguments(
        "p: String = null",
        "null",
        "'null' needs a type that may be missing; write 'p: String? = null'"
    )]
    [Arguments("p: List<Int> = null", "null", "write 'p: List<Int>? = null'")]
    [Arguments("p: List<Int>? = 1", "1", "takes only 'null'")]
    [Arguments("p: Uuid = \"8b5c1c3e-6a51-4d3e-9b52-0d5f7f9c1a11\"", "\"", "takes no default")]
    [Arguments("p: DateTime? = \"2026-01-01T00:00:00Z\"", "\"", "takes only 'null'")]
    [Arguments("p: Int = \"a\"", "\"", "is not a value of type 'Int'")]
    [Arguments("p: Int = 1.5", "1.5", "is not a value of type 'Int'")]
    [Arguments("p: Int = 2147483648", "2147483648", "is not a value of type 'Int'")]
    [Arguments("p: Byte = -1", "-1", "is not a value of type 'Byte'")]
    [Arguments("p: Double = 1e999", "1e999", "is not a value of type 'Double'")]
    [Arguments(
        "p: Decimal = 0.12345678901234567890123456789012",
        "0.1",
        "is not a value of type 'Decimal'"
    )]
    [Arguments("p: Bool = 1", "1", "is not a value of type 'Bool'")]
    [Arguments("p: String = true", "true", "is not a value of type 'String'")]
    [Arguments("p: Char = \"ab\"", "\"", "is not a value of type 'Char'")]
    [Arguments("p: Int = other", "other", "a number, a text, 'true', 'false' or 'null'")]
    public async Task What_is_no_default_is_said_at_the_value(
        string parameter,
        string at,
        string message
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Article select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM001 '{at}");
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("p: optional String", "p: String? = null")]
    [Arguments("p: optional String?", "p: String? = null")]
    [Arguments("p: optional List<Int>", "p: List<Int>? = null")]
    [Arguments("p: optional Author", "p: Author? = null")]
    public async Task The_word_optional_shows_the_line_to_write(string parameter, string line)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Article select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 'optional':");
        await Assert.That(diagnostics[0]).EndsWith($"write '{line}'");
    }

    [Test]
    public async Task In_a_mutation_the_line_to_write_has_no_default()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, p: optional String) { update Author a where a.id == id set { a.nick = p } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 'optional':");
        await Assert.That(diagnostics[0]).EndsWith("write 'p: String?'");
    }

    [Test]
    [Arguments("p: String? = null")]
    [Arguments("p: String = \"x\"")]
    [Arguments("p: Bool = false")]
    public async Task No_parameter_of_a_mutation_has_a_default(string parameter)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(id: Uuid, {parameter}) {{ delete Author a where a.id == id }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM062 'p':");
    }

    [Test]
    [Arguments("p: Int = 1, q: Int", true)]
    [Arguments("p: Int? = null, q: Int?", true)]
    [Arguments("p: Int?, q: Int = 1, r: Int? = null", false)]
    public async Task One_without_a_default_comes_first(string parameters, bool isRefused)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query u({parameters}) {{ from a in Article select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(isRefused ? 1 : 0);

        if (isRefused)
        {
            await Assert.That(diagnostics[0]).StartsWith("ORM063 'q':");
        }
    }

    [Test]
    [Arguments("p: Int?")]
    [Arguments("p: Int? = null")]
    [Arguments("p: Int? = 20")]
    public async Task When_takes_every_parameter_that_may_be_missing(string parameter)
    {
        var unit =
            $"query q({parameter}) {{ from a in Article where a.words == p when p order by a.id take p when p select a }}";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains("if (p != null)");
        await Assert.That(UnitRun.Generated(unit)).Contains("p.Value");
    }

    [Test]
    [Arguments("query q(p: Int = 20) { from a in Article where a.words == p when p select a }")]
    [Arguments("query q(p: Int) { from a in Article where a.words == p when p select a }")]
    [Arguments("mutation m(p: Int?) { delete Article a where a.words == 1 when p }")]
    public async Task When_takes_no_other_parameter(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM069 'p':");
    }

    // A default says what the caller may leave out, and changes nothing of what the value is in the query.
    [Test]
    [Arguments("where a.words == (p ?? 1)")]
    [Arguments("where p is null || a.words > 0")]
    [Arguments("where a.words == (p ?? 1) where a.words == p when p")]
    [Arguments("let x = p ?? 1; where a.words == x")]
    public async Task Outside_when_it_is_a_value_that_may_be_missing(string clauses)
    {
        foreach (var parameter in new[] { "p: Int?", "p: Int? = null", "p: Int? = 20" })
        {
            await Assert
                .That(
                    UnitRun.Diagnostics(
                        $"query q({parameter}) {{ from a in Article {clauses} select a }}"
                    )
                )
                .IsEmpty();
        }
    }

    [Test]
    [Arguments("p: Int?", "ORM065 ")]
    [Arguments("p: Int? = 20", "ORM065 ")]
    [Arguments("p: Int? = null", "ORM061 'p':")]
    public async Task Outside_when_it_is_not_compared(string parameter, string expected)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Article where a.words == p select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(expected);
        await Assert.That(diagnostics[0]).Contains("when p'");
    }

    // The 'when' is written already, so it is not what the clause lacks.
    [Test]
    [Arguments("when p")]
    [Arguments("when p && o")]
    public async Task A_let_of_it_is_told_beside_a_use_of_it_under_when(string guards)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(p: Int? = null, o: Int? = null) {{ from a in Article let x = p; where a.words == x || a.words == p {guards} select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert.That(diagnostics[0]).DoesNotContain("when p'");
    }

    [Test]
    [Arguments("take p", "p: Int = -1", "take")]
    [Arguments("skip p", "p: Int = -1", "skip")]
    [Arguments("take p when p", "p: Int? = -1", "take")]
    [Arguments("pick p per a.writer", "p: Int = -1", "pick")]
    public async Task A_page_refuses_a_default_under_zero(
        string clause,
        string parameter,
        string keyword
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Article order by a.id {clause} select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM068 '-1':");
        await Assert.That(diagnostics[0]).Contains($"'{keyword}'");
    }

    [Test]
    [Arguments("p: Set<Int> = null", "ORM001 'null':", "takes no default; leave out '= null'")]
    [Arguments("p: Set<Int> = 1", "ORM001 '1':", "takes no default; leave out '= 1'")]
    [Arguments("p: Set<Int>? = 1", "ORM333 '?':", "neither it nor its items may be missing")]
    [Arguments(
        "p: Map<Int, String> = null",
        "ORM001 'null':",
        "takes no default; leave out '= null'"
    )]
    public async Task What_takes_no_default_is_not_told_to_write_one(
        string parameter,
        string expected,
        string message
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Article select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(expected);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    // Zero written with a sign is not under zero.
    [Test]
    [Arguments("take p", "p: Int = -0")]
    [Arguments("skip p", "p: Int = -0")]
    public async Task A_page_takes_a_default_of_minus_zero(string clause, string parameter)
    {
        var unit = $"query q({parameter}) {{ from a in Article order by a.id {clause} select a }}";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    // The default that was refused is all that is said: a use of the parameter adds nothing.
    [Test]
    public async Task A_refused_default_is_the_one_error_where_the_parameter_is_used()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(p: Int? = \"x\") { from a in Article where a.words == p select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 '\"x\"':");
    }

    // The value was read before the clause, and what else it is made of may be missing too.
    [Test]
    public async Task A_let_of_it_is_not_compared_under_when()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(p: Int? = null, o: Int? = null) { from a in Article let x = p + o; where a.words == x when p select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
    }

    [Test]
    [Arguments("where a.words in p", "ORM061 'p':")]
    [Arguments("let x = a.words in p; where x", "ORM065 'p':")]
    public async Task A_list_that_may_be_missing_is_read_under_when_alone(
        string clauses,
        string expected
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(p: List<Int>? = null) {{ from a in Article {clauses} select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(expected);
    }

    [Test]
    [Arguments("query q(p: List<Int>?) { from a in Article where a.words in p when p select a }")]
    [Arguments("query q(p: List<Int>? = 1) { from a in Article select a }", "ORM001")]
    [Arguments("query q(p: Set<String>? = null) { from a in Article select a }")]
    [Arguments("query q(p: optional Set<String>) { from a in Article select a }")]
    [Arguments("mutation m(p: List<Int>?) { delete Article a where a.words in p }")]
    public async Task Elsewhere_a_collection_is_never_missing(string unit, string code = "ORM333")
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(code + " ");
    }

    // What is made of a missing value may be a number, which would hide that it is missing.
    [Test]
    [Arguments("count(from b in Article select distinct b.words + p) > a.words")]
    [Arguments("p is not null || a.words == p")]
    [Arguments("a.words == (p ?? 1) || a.words > p + 1")]
    public async Task A_clause_that_needs_the_value_shows_the_when(string condition)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(p: Int? = null) {{ from a in Article where {condition} select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM061 'p':");
        await Assert.That(diagnostics[0]).EndsWith($"write 'where {condition} when p'");
    }

    [Test]
    [Arguments("where a.words == (p ?? 1)")]
    [Arguments("where p is null || a.words == (p ?? 1)")]
    [Arguments("where a.words + (p ?? 0) > 1")]
    public async Task A_clause_that_says_what_a_missing_value_is_needs_no_when(string clause)
    {
        await Assert
            .That(
                UnitRun.Diagnostics(
                    $"query q(p: Int? = null) {{ from a in Article {clause} select a }}"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task The_key_of_an_entity_follows_the_same_rule()
    {
        const string seat =
            "entity Seat { row: Int; column: Int; label: String @unique; rules { primary(row, column) } }\n"
            + "entity Ticket { id: Uuid @primary; seat: Seat; other: Seat? by (label) }\n";

        var unit =
            seat
            + "query q(seat: Seat?, other: Seat? by (label) = null) { from t in Ticket "
            + "where t.seat == seat when seat where t.other == other when other select t }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains("SeatKey? seat, ");
        await Assert.That(UnitRun.Generated(unit)).Contains("SeatByLabel? other = default,");
        await Assert.That(UnitRun.Generated(unit)).Contains("seat.Value.Row");
    }

    [Test]
    public async Task A_type_of_the_user_takes_only_null()
    {
        const string scalar =
            "@csharp(\"Shop.Rank\", converter: \"Shop.RankConverter\")\nscalar Rank extending Int\n";

        var taken = UnitRun.Diagnostics(
            scalar + "query q(p: Rank? = null) { from a in Article select a }"
        );

        var refused = UnitRun.Diagnostics(
            scalar + "query q(p: Rank = 1) { from a in Article select a }"
        );

        await Assert.That(taken.Where(x => x.Contains("'p'"))).IsEmpty();
        await Assert
            .That(refused.Any(x => x.StartsWith("ORM001 '1'", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task What_the_defaults_give_compiles()
    {
        var unit =
            "query q(a: Int = -20, b: String = \"say \\\"hi\\\" \\\\ to\\nall\", c: Bool = true, "
            + "d: Decimal = 1.5, e: Long = -9223372036854775808, f: Char = \"'\", g: Byte = 1, h: Double = 1e3, "
            + "i: Float = 1.5, j: Short = -2, k: Int? = 20, l: String? = \"x\", m: List<Int>? = null, n: DateTime? = null) "
            + "{ from r in Article where r.words == a && r.title == b && r.done == c where r.words in m when m select r }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
        await Assert
            .That(UnitRun.Generated(unit))
            .Contains("string b = \"say \\\"hi\\\" \\\\ to\\nall\", bool c = true");
    }
}
