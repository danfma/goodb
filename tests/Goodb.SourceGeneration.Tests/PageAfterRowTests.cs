using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>122: <c>after</c> beside each key of an <c>order by</c> says which row a page begins after.</summary>
public sealed class PageAfterRowTests
{
    private const string Parameters =
        "at: DateTime, last: Uuid, n: Int, size: Int, wide: Long, text: String, rate: Double, past: DateTime?, gone: Uuid?";

    private const string Position = "order by a.created after at, a.id after last";

    [Test]
    [Arguments("a.created after at, a.id after last", "(\\\"created\\\", \\\"id\\\") > ($1, $2)")]
    [Arguments(
        "a.created descending after at, a.id descending after last",
        "(\\\"created\\\", \\\"id\\\") < ($1, $2)"
    )]
    [Arguments("a.id after last", "\\\"id\\\" > $1")]
    [Arguments("a.id descending after last", "\\\"id\\\" < $1")]
    public async Task One_direction_is_one_comparison(string keys, string condition)
    {
        var generated = Generated($"from a in Article order by {keys} take 20 select {{ a.id }}");

        await Assert.That(Unescaped(generated)).Contains($"WHERE {Unescaped(condition)} ORDER BY");
    }

    [Test]
    public async Task Directions_that_differ_bound_the_first_key()
    {
        var generated = Generated(
            "from a in Article order by a.created descending after at, a.id after last select { a.id }"
        );

        await Assert
            .That(Unescaped(generated))
            .Contains(
                "WHERE \"created\" <= $1 AND (\"created\" < $1 OR \"id\" > $2) ORDER BY \"created\" DESC, \"id\" ASC"
            );
    }

    [Test]
    public async Task Three_keys_of_directions_that_differ_are_judged_one_inside_the_other()
    {
        var generated = Generated(
            "from a in Article order by a.words descending after n, a.created after at, a.id descending after last select { a.id }"
        );

        await Assert
            .That(Unescaped(generated))
            .Contains(
                "WHERE \"words\" <= $1 AND (\"words\" < $1 OR (\"created\" >= $2 AND (\"created\" > $2 OR \"id\" < $3))) ORDER BY"
            );
    }

    [Test]
    public async Task Its_when_leaves_the_position_out_and_keeps_the_order()
    {
        var unit = Unit(
            "from a in Article order by a.created descending after past, a.id descending after gone when past && gone take 20 select { a.id }"
        );

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();

        var generated = Unescaped(UnitRun.Generated(unit));

        await Assert.That(generated).Contains("(\"created\", \"id\") < (");
        await Assert.That(generated).Contains("ORDER BY \"created\" DESC, \"id\" DESC");
    }

    [Test]
    [Arguments(
        "from a in Article where a.rating is not null order by a.rating after rate, a.id after last"
    )]
    [Arguments(
        "from a in Article where a.rating >= rate order by a.rating after rate, a.id after last"
    )]
    [Arguments(
        "from a in Article order by a.rating after rate, a.id after last where a.rating is not null"
    )]
    [Arguments("from a in Article where a.id == last order by a.created after at")]
    [Arguments(
        "from a in Article where a.words > n order by a.writer.id after last, a.id after last"
    )]
    [Arguments("from a in Article join w in a.writer order by w.name after text, a.id after last")]
    [Arguments("from a in Article order by length(a.title) after n, a.id after last")]
    [Arguments(
        "from a in Article order by a.title pick 1 per a.writer order by a.created after at, a.id after last"
    )]
    [Arguments(
        "from a in Article order by a.title, a.id take 50 order by a.created after at, a.id after last"
    )]
    [Arguments(
        "from a in Article where length(a.editor.nick) is not null order by length(a.editor.nick) after n, a.id after last"
    )]
    [Arguments(
        "from a in Article where a.words > 1 && (length((a.editor.nick)) + 1) >= n order by length(a.editor.nick) + 1 after n, a.id after last"
    )]
    [Arguments(
        "from a in Article let key = a.rating * 2.0 where key is not null order by key after rate, a.id after last"
    )]
    [Arguments(
        "from a in Article let k = length(a.editor.nick) where k is not null order by k after n, a.id after last"
    )]
    [Arguments(
        "from a in Article let k = max(from t in a.tags select length(t.label)) where k is not null order by k after n, a.id after last"
    )]
    [Arguments(
        "from a in Article where a.rating is not null order by a.created, a.id take 30 order by a.rating after rate, a.id after last"
    )]
    [Arguments(
        "from a in Article where a.rating is not null order by a.created, a.id pick 1 per a.writer order by a.rating after rate, a.id after last"
    )]
    [Arguments(
        "from a in Article where a.rating > rate order by a.created take 30 order by a.words, a.id take 20 order by a.rating after rate, a.id after last"
    )]
    [Arguments("let t = at from a in Article order by a.created after t, a.id after last")]
    [Arguments(
        "let t = max(from b in Article where b.id == last select b.created) ?? now() from a in Article order by a.created after t, a.id after last"
    )]
    [Arguments("from a in Article order by a.created after (at), a.id after last")]
    [Arguments("from a in Article order by a.created after at, a.id after last lock a to delete")]
    [Arguments(
        "from a in Article join w in a.writer order by w.name after text, a.id after last lock a to update"
    )]
    public async Task It_is_taken_where_the_pages_are_the_whole_list(string clauses)
    {
        var unit = Unit($"{clauses} select {{ a.id }}");

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
    }

    [Test]
    [Arguments("order by a.created after at, a.id", "a.id", "a.id after …")]
    [Arguments("order by a.created, a.id after last", "a.created", "a.created after …")]
    [Arguments("order by a.created after at", "a.created", "a.id after …")]
    [Arguments("order by a.created after at, a.title after text", "a.title", "a.id after …")]
    [Arguments(
        "order by a.rating after rate, a.id after last",
        "a.rating",
        "where a.rating is not null"
    )]
    [Arguments(
        "where length(a.editor.nick) > n || a.done order by length(a.editor.nick) after n, a.id after last",
        "length(a.editor.nick)",
        "write 'where length(a.editor.nick) is not null'"
    )]
    [Arguments(
        "where a.editor.nick is not null order by length(a.editor.nick) after n, a.id after last",
        "length(a.editor.nick)",
        "write 'where length(a.editor.nick) is not null'"
    )]
    [Arguments(
        "where a.rating is not null || a.done order by a.created, a.id take 30 order by a.rating after rate, a.id after last",
        "a.rating",
        "where a.rating is not null"
    )]
    [Arguments(
        "order by max(from t in a.tags select length(t.label)) after n, a.id after last",
        "max(",
        "'let key = …' after the 'from', and write 'where key is not null'"
    )]
    // It has a name already.
    [Arguments(
        "let longest = max(from t in a.tags select length(t.label)) order by longest after n, a.id after last",
        "longest",
        "write 'where longest is not null'"
    )]
    [Arguments(
        "where a.rating is not null when past order by a.rating after rate, a.id after last",
        "a.rating",
        "where a.rating is not null"
    )]
    [Arguments(
        "where a.id == gone when gone order by a.created after at",
        "a.created",
        "a.id after …"
    )]
    [Arguments(
        "join b in Article on b.words == a.words order by a.created after at, a.id after last",
        "a.id",
        "b.id after …"
    )]
    [Arguments(
        "left join b in Article on b.words == a.words order by a.created after at, a.id after last",
        "a.id",
        "b.id after …"
    )]
    [Arguments(
        "order by (a.rating) after rate, a.id after last",
        "(a.rating)",
        "write 'where a.rating is not null'"
    )]
    [Arguments(
        "order by a.rating * 2.0 after rate, a.id after last",
        "*",
        "'let key = …' after the 'from', and write 'where key is not null'"
    )]
    [Arguments("order by a.writer after last, a.id after last", "a.writer", "a.writer.id")]
    [Arguments("order by a.words after 3, a.id after last", "3", "a parameter")]
    [Arguments("order by a.words after n + 1, a.id after last", "+", "a parameter")]
    [Arguments("order by a.words after wide, a.id after last", "wide", "as a Long")]
    [Arguments(
        "let t = a.created order by a.created after t, a.id after last",
        "t",
        "before the 'from'"
    )]
    [Arguments(Position + " skip n", "skip", "take one of the two away")]
    [Arguments(Position + " pick 1 per a.writer", "pick", "after the 'pick'")]
    [Arguments(Position + " order by a.title", "a.title", "one 'order by'")]
    [Arguments(
        "order by a.created after past when past, a.id after gone when gone",
        "when",
        "one 'when' after the last key"
    )]
    [Arguments(
        "group a by a.words into g order by g.words after n",
        "n",
        "from a in (from … order by … after … take … select { … }) group …"
    )]
    public async Task What_it_lacks_is_said_with_the_correction(
        string clauses,
        string place,
        string correction
    )
    {
        var select = clauses.Contains("into g", StringComparison.Ordinal) ? "g.words" : "a.id";

        var said = UnitRun.Diagnostics(Unit($"from a in Article {clauses} select {{ {select} }}"));

        await Assert.That(said.Length).IsEqualTo(1).Because(string.Join('\n', said));
        await Assert.That(said[0]).StartsWith($"ORM712 '{place}").And.Contains(correction);
    }

    // The correction that is said of a 'group'.
    [Test]
    public async Task The_page_of_the_rows_of_a_group_is_a_query_that_is_the_source()
    {
        var unit = Unit(
            "from a in (from b in Article order by b.created after at, b.id after last take 20 select { b.words }) group a by a.words into g select { g.words; rows = count(g) }"
        );

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    [Arguments("", "ORM712")]
    [Arguments("@pure ", null)]
    public async Task A_key_that_calls_the_database_has_to_be_pure(string pure, string? refusal)
    {
        var said = UnitRun.Diagnostics(
            $"{pure}function weight(text: String): Int = postgres::\"weight\", sqlite::\"weight\"\n"
                + Unit(
                    "from a in Article order by weight(a.title) after n, a.id after last select { a.id }"
                )
        );

        if (refusal is null)
        {
            await Assert.That(said).IsEmpty();

            return;
        }

        await Assert.That(said.Length).IsEqualTo(1).Because(string.Join('\n', said));
        await Assert
            .That(said[0])
            .StartsWith($"{refusal} 'weight(a.title)")
            .And.Contains("'@pure'");
    }

    // Each statement reads the article that the value comes of in one place, whether each bound is written again or not.
    [Test]
    [Arguments("a.created descending after t, a.id after last", "b.created", "now()", "")]
    [Arguments("a.created descending after t, a.id after last", "b.created", "at", "")]
    [Arguments("a.created after t, a.id after last", "b.created", "now()", "")]
    [Arguments(
        "a.words after n, a.created descending after t, a.id after last",
        "b.created",
        "at",
        ""
    )]
    [Arguments("a.price after t, a.id after last", "b.price", "0.0", "")]
    [Arguments("length(a.title) after t, a.id after last", "b.words", "0", "")]
    // One value beside two keys.
    [Arguments(
        "length(a.title) after n, a.words after t, a.order after t, a.id after last",
        "b.words",
        "0",
        ""
    )]
    [Arguments(
        "a.created descending after t, a.id after last",
        "b.created",
        "at",
        "order by w.id take 5"
    )]
    public async Task A_value_of_a_let_is_computed_once_for_each_row_around(
        string keys,
        string member,
        string otherwise,
        string page
    )
    {
        var generated = Generated(
            $"from w in Author {page} select {{ w.id; found = (let t = max(from b in Article where b.id == last select {member}) ?? {otherwise} from a in Article where a.writer.id == w.id order by {keys} take 3 select {{ a.id }}) }}"
        );

        var statements = Unescaped(generated)
            .Split('\n')
            .Where(x => x.Contains("max(\"b\"", StringComparison.Ordinal))
            .ToList();

        await Assert.That(statements.Count).IsEqualTo(2);

        foreach (var statement in statements)
        {
            await Assert.That(Count(statement, "max(\"b\"")).IsEqualTo(1).Because(statement);
        }
    }

    [Test]
    [Arguments("", "now()")]
    [Arguments("descending ", "now()")]
    [Arguments("", "at")]
    [Arguments("descending ", "at")]
    public async Task A_value_of_a_let_is_computed_once(string direction, string otherwise)
    {
        var generated = Generated(
            $"let t = max(from b in Article where b.id == last select b.created) ?? {otherwise} from a in Article order by a.created {direction}after t, a.id after last select {{ a.id }}"
        );

        await Assert.That(Count(Sql(generated), "max(")).IsEqualTo(1).Because(Sql(generated));
    }

    // The page would be empty, and nobody would be told.
    [Test]
    public async Task A_let_that_may_be_missing_needs_a_value_in_its_place()
    {
        var said = UnitRun.Diagnostics(
            Unit(
                "let t = max(from b in Article where b.id == last select b.created) from a in Article order by a.created after t, a.id after last select { a.id }"
            )
        );

        await Assert.That(said.Length).IsEqualTo(1).Because(string.Join('\n', said));
        await Assert.That(said[0]).StartsWith("ORM712 't'").And.Contains("'??'");
    }

    [Test]
    public async Task A_parameter_that_may_be_missing_needs_the_when()
    {
        var said = UnitRun.DiagnosticIds(
            Unit("from a in Article order by a.id after gone select { a.id }")
        );

        await Assert.That(said.Length).IsEqualTo(1);
        await Assert.That(said[0]).IsIn("ORM061", "ORM065");
    }

    [Test]
    [Arguments("update Article a where a.done order by a.id after last take 1 set { a.words = 1 }")]
    [Arguments("delete Article a where a.done order by a.id after last take 1")]
    [Arguments("delete Article a where a.done order by a.id after last")]
    public async Task A_command_has_no_pages(string command)
    {
        var said = UnitRun.DiagnosticIds($"mutation m(last: Uuid) {{ {command} }}");

        await Assert.That(said).Contains("ORM650").And.DoesNotContain("ORM712");
    }

    [Test]
    public async Task Its_word_stays_free_as_a_name()
    {
        var unit =
            "query q(after: Uuid) { from a in Article order by a.id after after select { a.id } }\n"
            + "query r() { from after in Article order by after.title, after.id select { after.id } }\n"
            + "query s(after: Int) { from a in Article where a.words > after select { a.id } }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    private static string Unit(string body) => $"query q({Parameters}) {{ {body} }}";

    private static int Count(string text, string part) =>
        text.Split(part, StringSplitOptions.None).Length - 1;

    // The statement of PostgreSQL, which stands in the generated code once.
    private static string Sql(string generated) =>
        Unescaped(generated)
            .Split('\n')
            .First(x =>
                x.Contains("SELECT", StringComparison.Ordinal)
                && x.Contains("max(", StringComparison.Ordinal)
            );

    private static string Unescaped(string generated) =>
        generated.Replace("\\\"", "\"", StringComparison.Ordinal);

    private static string Generated(string body)
    {
        var unit = Unit(body);
        var said = UnitRun.Diagnostics(unit);

        return said.Length == 0
            ? UnitRun.Generated(unit)
            : throw new InvalidOperationException(string.Join('\n', said));
    }
}
