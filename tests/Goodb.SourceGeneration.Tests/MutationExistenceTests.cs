using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>any</c> and <c>all</c> over a query in the <c>where</c> of an update and of a delete (104).</summary>
public sealed class MutationExistenceTests
{
    [Test]
    public async Task The_query_is_correlated_with_the_row_that_is_written()
    {
        var generated = Accepted(
            "delete Article a where a.words == 1 && !any(from t in Tag where t.article.id == a.id)"
        );

        await Assert
            .That(generated)
            .Contains(
                "DELETE FROM \"app\".\"article\" AS \"a\" WHERE \"words\" = $1 AND NOT EXISTS (SELECT 1 FROM \"app\".\"tag\" \"t\" WHERE \"t\".\"article_id\" = \"a\".\"id\")"
            );
    }

    [Test]
    [Arguments("delete Article a where all(from t in a.tags select t.label == name)")]
    [Arguments("delete Article a where any(from t in a.tags where t.label == name)")]
    [Arguments("delete Article a where any(from t in a.tags where t.article.writer.name == name)")]
    [Arguments(
        "delete Article a where any(from b in Article where b.writer.name == a.writer.name)"
    )]
    [Arguments("delete Article a where a.writer.name == name && !any(from t in a.tags)")]
    [Arguments("delete Article a where a.editor.name == name || !any(from t in a.tags)")]
    [Arguments("delete Article a where any(from t in a.tags) where a.words > 1")]
    [Arguments(
        "delete Article a where any(from t in a.tags where any(from b in Article where b.title == t.label))"
    )]
    [Arguments("delete Article a where any(from t in a.tags) returning a.id")]
    [Arguments("update Article a where any(from t in a.tags) set { a.title = name }")]
    [Arguments(
        "with x = (update Article a where any(from t in a.tags) set { a.title = name }); delete Tag t where t.label == name"
    )]
    [Arguments("atomic { delete Article a where any(from t in a.tags) }")]
    public async Task What_a_write_takes_compiles(string write)
    {
        await Assert.That(Accepted(write)).Contains("EXISTS (SELECT 1");
    }

    [Test]
    [Arguments("delete Article a where count(from t in a.tags) == 0", "count")]
    [Arguments("delete Article a where a.words > max(from b in Article select b.words)", "max")]
    [Arguments("update Article a where a.words == 1 set { a.done = any(from t in a.tags) }", "any")]
    [Arguments(
        "insert Tag t { t.id = id; t.label = name; t.article.id = id } returning t.id; update Article a where a.id == id set { a.done = all(from t in a.tags select t.label == name) }",
        "all"
    )]
    [Arguments("delete Article a where any(a.tags)", "any(a.tags)")]
    public async Task Elsewhere_and_other_aggregates_stay_refused(string write, string at)
    {
        var told = UnitRun.Diagnostics(Unit(write));

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith($"ORM612 '{at}'")
            .And.Contains("in the 'where' of an 'update' or of a 'delete'");
    }

    [Test]
    [Arguments("delete Article a where any(from a in Tag where a.label == name)")]
    [Arguments("delete Article a where any(from name in Tag where name.label == \"x\")")]
    [Arguments("delete Article a where any(from t in Tag where t.label == name)")]
    [Arguments("delete Article a where any(from t in Nothing where t.id == a.id)")]
    [Arguments("delete Article a where any(from t in a.tags where t.nope == name)")]
    [Arguments("delete Article a where any(from t in a.tags where t.label == maybe)")]
    [Arguments("delete Article a where any(from t in a.tags where t.label == name")]
    [Arguments("delete Article a where all(from t in a.tags)")]
    [Arguments("delete Article a where a.tags.Contains(id)")]
    public async Task A_query_that_cannot_be_read_writes_no_command(string write)
    {
        var unit = Unit(write);

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsNotEmpty();

        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("DELETE FROM");
    }

    [Test]
    [Arguments("a.words == 1 && any(from t in a.tags where t.label == maybe)")]
    [Arguments(
        "a.words == 1 && !any(from t in a.tags where count(from u in a.tags where u.label == maybe) > 1)"
    )]
    public async Task A_parameter_that_may_be_missing_is_not_told_to_be_left_out(string condition)
    {
        var told = UnitRun.Diagnostics(Unit($"delete Article a where {condition}"));

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).Contains("'maybe' may be missing").And.Contains("'??'");
        await Assert.That(told[0]).DoesNotContain("when");
    }

    private static string Unit(string write) =>
        $"mutation m(id: Uuid, name: String, maybe: String?) {{ {write} }}";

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
