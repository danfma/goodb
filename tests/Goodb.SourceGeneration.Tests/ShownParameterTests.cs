using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// What a condition shows of a parameter <c>name: Type?</c> is read as there (#423): on the right of <c>&amp;&amp;</c> and
/// <c>||</c>, and in the values of a <c>? :</c>.
/// </summary>
public sealed class ShownParameterTests
{
    private const string Functions = """
        function plain(value: Int): Int = "plain"
        function doubled(value: Int) { value * 2 }
        function same(value: Int?, other: Int) { value is not null && value == other }
        function or_zero(value: Int?) { value is not null ? value : 0 }
        function or_half(value: Double?) { value is not null ? value : 0.5 }

        """;

    [Test]
    // '&&' and '||', each with the test that leaves the right side alone to decide.
    [Arguments("p is not null && a.words == p")]
    [Arguments("p is null || a.words == p")]
    // A chain, whichever way it is grouped, and parentheses.
    [Arguments("a.done && p is not null && a.words > 1 && a.words == p")]
    [Arguments("p is not null && (a.done && a.words == p)")]
    [Arguments("(a.done && (p is not null)) && a.words == p")]
    [Arguments("a.done || p is null || a.words == p")]
    [Arguments("a.done || (p is not null && a.words == p)")]
    [Arguments("(p is not null && a.words == p) || (q is not null && a.order == q)")]
    [Arguments("p is not null && q is not null && a.words == p && a.order == q")]
    [Arguments("(p is null || q is null) || a.words == p + q")]
    // Each side shows it, so that whichever holds does.
    [Arguments("(p is not null && a.done || p is not null && a.order > 1) && a.words == p")]
    [Arguments("p is null && a.done || p is not null && a.words == p")]
    // '!'.
    [Arguments("!(p is null) && a.words == p")]
    [Arguments("!(p is not null) || a.words == p")]
    [Arguments("!(p is null || a.done) && a.words == p")]
    [Arguments("!(p is not null && a.done) || a.words == p")]
    [Arguments("!(!(p is not null)) && a.words == p")]
    [Arguments("!(p is not null && a.words == p)")]
    // '? :', nested too.
    [Arguments("p is not null ? a.words == p : a.done")]
    [Arguments("p is null ? a.done : a.words == p")]
    [Arguments("p is null ? a.done : a.order > 1 ? a.words == p : a.words > p")]
    [Arguments("a.words == (p is not null && a.done ? p : 1)")]
    [Arguments("a.words > (p is null ? 1 : p)")]
    [Arguments("a.words > (p is null || a.done ? 1 : p)")]
    // What is made of it is there too.
    [Arguments("p is not null && a.words > p * 2 + 1")]
    [Arguments("p is not null && a.words > -p")]
    [Arguments("p is not null && (a.done || p in [1, 2])")]
    [Arguments("p is not null && a.words > (a.done ? p : 1)")]
    [Arguments("p is not null && plain(p) == a.words")]
    [Arguments("p is not null && doubled(p) == a.words")]
    [Arguments("p is not null && same(p, a.words)")]
    // A query inside the condition, its 'let' and what it selects.
    [Arguments("p is not null && any(from b in Article where b.id == a.id && b.words == p)")]
    [Arguments(
        "p is not null && any(from b in Article let x = b.words == p; where b.id == a.id && x)"
    )]
    [Arguments(
        "p is not null && any(from b in Article let x = p + 1; where b.id == a.id && b.words > x && b.order < x)"
    )]
    [Arguments("any(from b in Article where p is not null && b.id == a.id && b.words == p)")]
    // Forms that were taken before stay so.
    [Arguments("p is null || a.words == (p ?? 1)")]
    [Arguments("p is not null && a.words == (p ?? 1)")]
    [Arguments("p is not null && a.words > (p + 1 ?? 1)")]
    [Arguments("p is not null && (p is null || a.words == p)")]
    public async Task What_is_shown_to_be_there_is_read_as_there(string condition)
    {
        await Assert.That(Judged("p: Int?, q: Int?", condition)).IsEmpty();
        await Assert.That(Judged("p: Int? = null, q: Int? = null", condition)).IsEmpty();
        await Assert.That(JudgedInADelete("p: Int?, q: Int?", condition)).IsEmpty();
    }

    [Test]
    // The test that leaves the other side to decide shows that there is none.
    [Arguments("p is null && a.words == p")]
    [Arguments("p is not null || a.words == p")]
    [Arguments("p is null ? a.words == p : a.done")]
    [Arguments("p is not null ? a.done : a.words == p")]
    [Arguments("!(p is not null) && a.words == p")]
    [Arguments("!(p is null) || a.words == p")]
    // One side alone shows nothing where the other may be why it holds.
    [Arguments("(p is not null || a.done) && a.words == p")]
    [Arguments("(p is null && a.done) || a.words == p")]
    [Arguments("!(p is null && a.done) && a.words == p")]
    [Arguments("p is null && a.done ? a.order > 1 : a.words == p")]
    // Outside of it, and before it.
    [Arguments("(p is not null && a.words == p) || a.words == p")]
    [Arguments("(p is not null ? a.done : a.done) && a.words == p")]
    [Arguments("a.words == p && p is not null")]
    [Arguments("(p is not null ? 1 : 2) == p")]
    [Arguments("any(from b in Article where p is not null) && a.words == p")]
    [Arguments("any(from b in Article where p is not null && b.done || b.words == p)")]
    // Another one, and what shows nothing of the parameter itself.
    [Arguments("q is not null && a.words == p")]
    [Arguments("a.words is not null && a.words == p")]
    [Arguments("same(p, a.words) && a.words == p")]
    [Arguments("(p ?? 1) == 1 && a.words == p")]
    public async Task What_is_not_shown_is_refused(string condition)
    {
        // A member that is always there is asked too, which is no concern of this one.
        await Assert
            .That(Judged("p: Int?, q: Int?", condition))
            .Contains(x =>
                x.StartsWith("ORM065 ", StringComparison.Ordinal)
                && x.Contains("'p' may be missing")
            );

        await Assert
            .That(Judged("p: Int? = null, q: Int? = null", condition))
            .Contains(x => x.StartsWith("ORM061 'p'", StringComparison.Ordinal));

        await Assert
            .That(JudgedInADelete("p: Int?, q: Int?", condition))
            .Contains(x =>
                x.StartsWith("ORM065 ", StringComparison.Ordinal)
                && x.Contains("'p' may be missing")
            );
    }

    // A parameter of a function may be missing as one of a unit may, and what is made of it may then be compared.
    [Test]
    [Arguments("same(p, a.words)")]
    [Arguments("a.words > or_zero(p)")]
    public async Task A_function_that_asks_by_itself_gives_a_value(string condition)
    {
        await Assert.That(Judged("p: Int?", condition)).IsEmpty();
        await Assert.That(JudgedInADelete("p: Int?", condition)).IsEmpty();
    }

    // Each was taken before a condition showed anything, when the value on the left was one that may be missing.
    [Test]
    [Arguments("a.words == (or_zero(p) ?? 1)")]
    [Arguments("a.rating == (or_half(a.rating) ?? 1.5)")]
    [Arguments("a.done == (same(p, a.words) ?? false)")]
    [Arguments("p is not null && a.rating == ((p ?? a.rating) ?? 1.5)")]
    public async Task A_fallback_after_it_is_still_taken(string condition)
    {
        await Assert.That(Judged("p: Int?", condition)).IsEmpty();
        await Assert.That(JudgedInADelete("p: Int?", condition)).IsEmpty();
    }

    // Alone it keeps or drops every row alike, and a forgotten alias beside it is still one.
    [Test]
    [Arguments("p is not null")]
    [Arguments("p is not null && a.done")]
    [Arguments("a.words > (p ?? 1) && p is not null")]
    [Arguments("p is null && a.done")]
    [Arguments("p is not null && words == p && a.done", "words: Int, ")]
    public async Task A_test_that_shows_nothing_to_another_condition_reads_no_member(
        string condition,
        string others = ""
    )
    {
        await Assert
            .That(JudgedInADelete(others + "p: Int?", condition))
            .Contains(x => x.StartsWith("ORM071 ", StringComparison.Ordinal));
    }

    // What was named before the condition was made before it was asked, wherever its name is read.
    [Test]
    [Arguments("let x = a.words == p; where p is not null && x")]
    [Arguments("let x = p; where p is not null && a.words == x")]
    [Arguments("let x = p + 1; where p is not null && a.words > x && a.order < x")]
    [Arguments(
        "let rows = (from b in Article where b.words == p select { b.id }); where p is not null && any(rows)"
    )]
    public async Task A_let_before_the_condition_is_read_as_it_was_written(string clauses)
    {
        await Assert
            .That(
                UnitRun.Diagnostics($"query q(p: Int?) {{ from a in Article {clauses} select a }}")
            )
            .Contains(x => x.Contains("'p' may be missing"));
    }

    [Test]
    [Arguments("String?", "p is not null && a.title == p")]
    [Arguments("String?", "p is not null && a.title < p")]
    [Arguments("String?", "p is not null && contains(a.title, p)")]
    [Arguments("String?", "p is not null && ends_with(a.title, p + \"x\")")]
    [Arguments("String?", "p is not null && (a.done || p like \"a%\")")]
    [Arguments("Bool?", "p is not null && a.done == p")]
    [Arguments("Bool?", "p is null || a.done && !(p)")]
    [Arguments("DateTime?", "p is not null && a.created >= p")]
    [Arguments("String?", "p is not null && (a.created in zone p).hour > 3")]
    [Arguments("Author?", "p is not null && a.writer == p")]
    [Arguments("Author?", "p is null || a.editor != p")]
    [Arguments("Code?", "p is not null && a.title == p")]
    public async Task Every_reader_of_it_takes_it(string type, string condition)
    {
        const string scalar = "scalar Code extending String\n";

        var query = $"query q(p: {type}) {{ from a in Article where {condition} select a }}";
        var mutation = $"mutation m(p: {type}) {{ delete Article a where {condition} }}";

        await Assert.That(UnitRun.Diagnostics(scalar + query)).IsEmpty();
        await Assert.That(UnitRun.Diagnostics(scalar + mutation)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(scalar + query + "\n" + mutation)).IsEmpty();
    }

    [Test]
    [Arguments("Int")]
    [Arguments("Uuid")]
    [Arguments("String")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    public async Task The_key_of_a_map_takes_it(string key)
    {
        var units =
            $"entity Box {{ id: Int @primary; labels: Map<{key}, String> }}\n"
            + $"query q(p: {key}?) {{ from b in Box where p is not null && has_key(b.labels, p) "
            + "select { b.id; label = p is null ? \"none\" : b.labels[p] ?? \"\" } }";

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(units)).IsEmpty();
    }

    [Test]
    [Arguments("Int")]
    [Arguments("Byte")]
    [Arguments("String")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Code")]
    public async Task A_list_takes_it(string element)
    {
        var units =
            "scalar Code extending String\n"
            + $"entity Box {{ id: Int @primary; value: {element} }}\n"
            + $"query q(p: List<{element}>? = null) {{ from b in Box where p is not null && b.value in p select b }}\n"
            + $"query r(p: List<{element}>? = null) {{ from b in Box where p is null || b.value not in p select b }}\n"
            + $"query s(p: List<{element}>? = null) {{ from b in Box select {{ b.id; given = p is not null }} }}";

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(units)).IsEmpty();
    }

    // The collection is that of before the condition, and what is sought in it is read where the condition is.
    [Test]
    [Arguments("where p is not null && p in b.sizes")]
    [Arguments(
        "let held = (from x in b.parts where x.size > 1 select x) where p is not null && any(from x in held where x.size == p)"
    )]
    [Arguments("where p is null || p not in b.sizes")]
    public async Task What_is_sought_in_a_collection_takes_it(string clauses)
    {
        var units =
            "entity Box { id: Int @primary; sizes: Set<Int>; parts: Set<Part> }\n"
            + "entity Part { id: Int @primary; box: Box; size: Int }\n"
            + $"query q(p: Int?) {{ from b in Box {clauses} select {{ b.id }} }}";

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(units)).IsEmpty();
    }

    [Test]
    public async Task A_list_that_is_not_shown_is_refused()
    {
        await Assert
            .That(Judged("p: List<Int>? = null", "p is null && a.words in p"))
            .Contains(x => x.StartsWith("ORM061 'p'", StringComparison.Ordinal));

        await Assert
            .That(
                UnitRun.Diagnostics(
                    "query q(p: List<Int>? = null) { from a in Article select { x = a.words in p } }"
                )
            )
            .Contains(x =>
                x.StartsWith("ORM065 'p'", StringComparison.Ordinal)
                && x.Contains("'p is not null && …'")
            );
    }

    [Test]
    [Arguments(
        "query q(p: Int?) { from a in Article where p is not null && a.words > max(from b in Article select b.words + p) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article select { x = p is not null && a.words == p ? 0 : 1 } }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article order by p is not null && a.words == p ? 0 : 1, a.id select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p is not null && a.words == p; where x select a }"
    )]
    [Arguments(
        "mutation m(p: Int?) { update Article a where p is not null && a.words == p set { a.done = true } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, p: Int?) { update Article a where a.id == id set { a.words = p is null ? a.words : p } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, p: String?) { insert Author a matched by a.id { a.id = id; a.name = \"x\" } "
            + "else update if p is not null && a.name == p { a.name = \"y\" } }"
    )]
    public async Task It_is_so_wherever_a_condition_or_a_value_is_written(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    // The same value is asked and compared, so it is bound once.
    [Test]
    public async Task The_test_and_the_comparison_read_one_value()
    {
        var generated = UnitRun.Generated(
            "mutation m(name: String, nick: String?) "
                + "{ delete Author a where a.name == name || (nick is not null && a.nick == nick) }"
        );

        await Assert.That(generated).Contains("= $1 OR ($2 IS NOT NULL AND");
        await Assert.That(generated).DoesNotContain("$3");
    }

    [Test]
    public async Task A_value_that_is_there_whatever_is_given_is_not_optional()
    {
        var generated = UnitRun.Generated(
            "query q(p: Int?) { from a in Article select { x = p is not null ? p : 0; y = p is not null ? p : null } }"
        );

        await Assert.That(generated).Contains("int X");
        await Assert.That(generated).Contains("int? Y");
    }

    [Test]
    public async Task A_page_still_takes_when_alone()
    {
        await Assert
            .That(
                UnitRun.Diagnostics(
                    "query q(p: Int?) { from a in Article where p is not null && a.words == p order by a.id take p select a }"
                )
            )
            .Contains(x => x.StartsWith("ORM065 'p'", StringComparison.Ordinal));

        await Assert
            .That(
                UnitRun.Diagnostics(
                    "query q(p: Int?) { from a in Article where p is not null "
                        + "&& any(from b in Article where b.id == a.id && b.words == p order by b.id take p) select a }"
                )
            )
            .Contains(x => x.StartsWith("ORM065 'p'", StringComparison.Ordinal));
    }

    // Each form is named where it goes: 'when' leaves a filter of a query out, and a write has none.
    [Test]
    public async Task The_message_names_what_can_be_written_there()
    {
        var ofQuery = Judged("p: Int?", "a.words == p").Single();
        var ofWrite = JudgedInADelete("p: Int?", "a.words == p").Single();

        await Assert.That(ofQuery).Contains("'p is not null && …'");
        await Assert.That(ofQuery).Contains("write 'when p'");
        await Assert.That(ofWrite).Contains("'p is not null && …'");
        await Assert.That(ofWrite).DoesNotContain("when p");

        // The bound of a page has no other way in a write than a parameter that is always there.
        string[] pagesOfWrites =
        [
            "update Job j where j.status == \"ready\" take p set { j.status = \"running\" }",
            "delete Article a where any(from t in a.tags order by t.id take p)",
        ];

        foreach (var write in pagesOfWrites)
        {
            var ofPage = JudgedWrite("p: Int?", write).Single();

            await Assert.That(ofPage).Contains("declare it without '?'");
            await Assert.That(ofPage).DoesNotContain("when p");
            await Assert.That(JudgedWrite("p: Int", write)).IsEmpty();
        }
    }

    private static string[] Judged(string parameters, string condition) =>
        UnitRun.Diagnostics(
            $"{Functions}query q({parameters}) {{ from a in Article where {condition} select a }}"
        );

    private static string[] JudgedInADelete(string parameters, string condition) =>
        JudgedWrite(parameters, $"delete Article a where {condition}");

    private static string[] JudgedWrite(string parameters, string write) =>
        UnitRun.Diagnostics(
            $"{Functions}entity Job {{ id: Int @primary; status: String }}\nmutation m({parameters}) {{ {write} }}"
        );
}
