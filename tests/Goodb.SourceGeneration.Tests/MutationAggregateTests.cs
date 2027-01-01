using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An aggregate over a query in the <c>set</c> of an update (112).</summary>
public sealed class MutationAggregateTests
{
    private const string Counted =
        "update Article a where a.id == id set { a.words = count(from t in Tag where t.article.id == a.id) }";

    [Test]
    public async Task The_query_is_correlated_with_the_row_that_is_updated()
    {
        await Assert
            .That(Accepted(Counted))
            .Contains(
                "UPDATE \"app\".\"article\" AS \"a\" SET \"words\" = (SELECT CAST(count(*) AS integer) FROM \"app\".\"tag\" \"t\" WHERE \"t\".\"article_id\" = \"a\".\"id\") WHERE \"id\" = $1"
            );
    }

    // SQLite writes a row before it computes the values of the next one, unless the update has a 'FROM'.
    [Test]
    public async Task On_SQLite_the_values_are_computed_before_a_row_is_written()
    {
        var generated = Accepted(Counted);

        await Assert
            .That(generated)
            .Contains("= \"a\".\"id\") FROM (SELECT 1) AS \"__once\" WHERE \"id\" = @p1");

        await Assert
            .That(Accepted("update Article a where a.id == id set { a.words = a.words + 1 }"))
            .DoesNotContain("__once");
    }

    [Test]
    [Arguments("a.words = sum(from b in Article select b.words)")]
    [Arguments("a.words += sum(from b in Article where b.writer.id == a.writer.id select b.words)")]
    [Arguments("a.words -= count(from t in a.tags)")]
    [Arguments("a.words = (max(from b in Article select b.words) ?? 0) + 1")]
    [Arguments("a.words = a.done ? count(from t in a.tags) : a.words")]
    [Arguments("a.rating = average(from b in Article select b.words)")]
    [Arguments("a.rating ??= max(from b in Article select b.rating)")]
    [Arguments("a.title = min(from t in a.tags select t.label) ?? a.title")]
    [Arguments("a.created = max(from b in Article select b.created) ?? now()")]
    [Arguments("a.price = sum(from b in Article select b.price)")]
    [Arguments("a.done = any(from t in a.tags where t.label == name)")]
    [Arguments("a.done = !all(from t in a.tags select t.label == name)")]
    [Arguments("a.words = count(from b in Article where b.editor.name == a.editor.name)")]
    [Arguments("a.words = sum(from t in a.tags select a.words)")]
    [Arguments("a.words = count(from t in a.tags select distinct t.label)")]
    public async Task What_the_set_of_an_update_takes_compiles(string assignment)
    {
        await Assert
            .That(Accepted($"update Article a where a.words == 1 set {{ {assignment} }}"))
            .Contains("(SELECT ");
    }

    [Test]
    [Arguments(
        "update Article a where a.done order by a.words take 3 set { a.words = count(from t in a.tags) } returning a.id"
    )]
    [Arguments(
        "with x = (update Article a where a.id == id set { a.words = count(from t in a.tags) }); delete Tag t where t.label == name"
    )]
    [Arguments(
        "atomic { update Article a where a.id == id set { a.words = count(from t in a.tags) }; delete Tag t where t.label == name }"
    )]
    [Arguments(
        "update Article a where any(from t in a.tags) set { a.title = name; a.words = count(from t in a.tags) }"
    )]
    public async Task Every_form_with_a_set_takes_one(string write)
    {
        await Assert.That(Accepted(write)).Contains("count(*)");
    }

    [Test]
    [Arguments(
        "update Tag t matched by t.id == id { t.label = max(from u in Tag select u.label) ?? name } else insert { t.label = name; t.article.id = id }",
        "max"
    )]
    [Arguments(
        "insert Tag t matched by t.id { t.id = id; t.label = name; t.article.id = id } else update { t.label = max(from u in Tag select u.label) ?? name }",
        "max"
    )]
    [Arguments(
        "insert Tag t { t.id = id; t.label = max(from u in Tag select u.label) ?? name; t.article.id = id }",
        "max"
    )]
    [Arguments(
        "update Article a where a.id == id set { a.words = count(a.tags) }",
        "count(a.tags)"
    )]
    [Arguments(
        "update Article a where a.id == id set { a.words = sum(a.tags.each.article.words) }",
        "sum(a.tags.each.article.words)"
    )]
    public async Task What_has_no_set_or_no_query_is_refused(string write, string at)
    {
        var told = UnitRun.Diagnostics(Unit(write));

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith($"ORM612 '{at}'")
            .And.Contains("in the 'set' of an 'update'");
    }

    [Test]
    [Arguments("a.words = count(from t in a.tags where t.label == maybe when maybe)")]
    [Arguments(
        "a.done = any(from t in a.tags where count(from u in a.tags where u.label == maybe when maybe) > 1)"
    )]
    public async Task A_filter_that_is_left_out_is_refused(string assignment)
    {
        var told = UnitRun.Diagnostics(Updated(assignment));

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith("ORM612 'when'")
            .And.Contains("in a query in the 'set' of an 'update'")
            .And.Contains("write another value");
    }

    [Test]
    [Arguments("a.words = max(from b in Article select b.words)")]
    [Arguments("a.words = min(from b in Article select b.words)")]
    [Arguments("a.words += max(from b in Article select b.words)")]
    [Arguments("a.created = max(from b in Article select b.created)")]
    public async Task A_value_of_no_rows_is_refused_for_a_required_member(string assignment)
    {
        var told = UnitRun.Diagnostics(Updated(assignment));

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith("ORM065")
            .And.Contains("is required and this value can be null");
    }

    [Test]
    [Arguments("a.words = count(from a in Tag)")]
    [Arguments("a.words = count(from t in Nothing)")]
    [Arguments("a.words = count(from t in a.tags where t.nope == name)")]
    [Arguments("a.words = count(from t in a.tags where t.label == maybe)")]
    [Arguments("a.words = count(from t in a.tags")]
    [Arguments("a.words = sum(from t in a.tags select t.label)")]
    [Arguments("a.words = count(from t in a.tags) + a.writer.name")]
    [Arguments("a.title = count(from t in a.tags)")]
    [Arguments("a.tags = count(from t in a.tags)")]
    [Arguments("a.editor = max(from b in Article select b.words)")]
    public async Task A_value_that_cannot_be_read_writes_no_command(string assignment)
    {
        var unit = Updated("a.title = name; " + assignment);

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsNotEmpty();
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("UPDATE ");
    }

    // The 'where' joins the writer in the query that chooses the rows, which the values are not in.
    [Test]
    public async Task A_member_behind_a_reference_that_the_where_read_is_refused_with_a_take()
    {
        var unit = Unit(
            "update Article a where a.writer.name == name take 3 set { a.title = a.writer.name }"
        );

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsEquivalentTo(["ORM065"]);
    }

    [Test]
    public async Task An_update_without_its_where_is_told_so()
    {
        var unit = Unit("update Article a set { a.words = count(from t in a.tags) }");

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    [Arguments("b.sizes += count(from t in Tag)")]
    [Arguments("b.sizes -= count(from t in Tag)")]
    [Arguments("b.stock[name] = count(from t in Tag)")]
    public async Task An_item_of_a_collection_takes_none(string assignment)
    {
        var unit =
            "entity Bin { id: Uuid @primary; sizes: Set<Int>; stock: Map<String, Int> }\n"
            + Unit($"update Bin b where b.id == id set {{ {assignment} }}");

        var told = UnitRun.Diagnostics(unit);

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith("ORM065")
            .And.Contains("a parameter, a literal or a 'with' binding");
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("UPDATE ");
    }

    [Test]
    [Arguments("b.stock[max(from t in Tag select t.label) ?? name] = 1")]
    [Arguments("b.stock[name] = 1; b.stock[min(from t in Tag select t.label) ?? name] = 1")]
    public async Task A_key_in_brackets_takes_none(string assignment)
    {
        var unit =
            "entity Bin { id: Uuid @primary; stock: Map<String, Int> }\n"
            + Unit($"update Bin b where b.id == id set {{ {assignment} }}");

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsEquivalentTo(["ORM612"]);
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("UPDATE ");
    }

    [Test]
    [Arguments("where t.id == id")]
    [Arguments("where t.article.title == name take 3")]
    public async Task A_collection_behind_a_reference_is_no_source(string rows)
    {
        var unit = Unit(
            $"update Tag t {rows} set {{ t.label = min(from u in t.article.tags select u.label) ?? name }}"
        );

        var told = UnitRun.Diagnostics(unit);

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).StartsWith("ORM065").And.Contains("not through a reference");
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("UPDATE ");
    }

    [Test]
    [Arguments("in", "'any(from …)'")]
    [Arguments("not in", "'!any(from …)'")]
    public async Task A_query_after_in_is_told_to_be_an_any(string word, string advice)
    {
        var units = new[]
        {
            $"query q() {{ from a in Article where a.id {word} (from t in Tag select t.article.id) select a }}",
            Unit($"delete Article a where a.id {word} (from t in Tag select t.article.id)"),
        };

        foreach (var unit in units)
        {
            var told = UnitRun.Diagnostics(unit);

            await Assert.That(told).HasSingleItem();

            await Assert
                .That(told[0])
                .StartsWith("ORM001 '('")
                .And.Contains($"'{word}' takes no query; write {advice}")
                .And.Contains(
                    $"{advice.Replace("'", "").Replace("(from …)", "")}(from x in (from b in Book … take 10 select b {{ id }}) where x.id == m.id)'"
                )
                .And.Contains($"for 'm.id {word} (from b in Book … take 10 select b.id)'");
        }
    }

    [Test]
    public async Task Where_no_query_is_taken_in_asks_for_a_list()
    {
        var told = UnitRun.Diagnostics(
            Unit(
                "insert Tag t { t.id = id; t.article.id = id; t.label = id in (from u in Tag select u.id) ? name : name }"
            )
        );

        await Assert.That(told[0]).StartsWith("ORM001").And.Contains("takes a list in brackets");
    }

    private static string Unit(string write) =>
        $"mutation m(id: Uuid, name: String, maybe: String?) {{ {write} }}";

    private static string Updated(string assignment) =>
        Unit($"update Article a where a.id == id set {{ {assignment} }}");

    private static string Accepted(string write)
    {
        var unit = Unit(write);

        var told = UnitRun
            .Diagnostics(unit)
            .Concat(UnitRun.CompileErrors(unit).Select(x => $"{x}"));

        var problems = string.Join("\n", told);

        return problems.Length == 0
            ? UnitRun.Generated(unit)
            : throw new InvalidOperationException(problems);
    }
}
