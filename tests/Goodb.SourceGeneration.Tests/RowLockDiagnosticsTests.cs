using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Which queries may lock their rows, and how the clause is written (059).</summary>
public sealed class RowLockDiagnosticsTests
{
    [Test]
    [Arguments("for")]
    [Arguments("for delete")]
    [Arguments("for no update")]
    [Arguments("for key update")]
    [Arguments("for update skip")]
    [Arguments("for update wait")]
    [Arguments("for update of")]
    [Arguments("for update of a,")]
    [Arguments("for update nowait skip locked")]
    [Arguments("for update for share")]
    [Arguments("for update take 1")]
    [Arguments("for update where a.done")]
    [Arguments("for update order by a.title")]
    public async Task A_clause_that_is_not_well_formed_is_refused(string clause)
    {
        var diagnostics = Diagnose($"from a in Article order by a.title {clause} select a");

        await Assert.That(diagnostics[0]).StartsWith("ORM490 ");
    }

    [Test]
    [Arguments("from a in Article for update select distinct { a.title }", "distinct")]
    [Arguments("from a in Article for update select { n = a.tags.Count() }", "Count")]
    [Arguments("from a in Article where a.tags.Any() for update select a", "Any")]
    [Arguments("from a in Article let n = a.tags.Count() for share select { n = n }", "Count")]
    [Arguments(
        "from a in Article order by a.title take 2 where a.done for update select a",
        "page"
    )]
    [Arguments("from a in Article order by a.title skip 1 for update select a", "'skip'")]
    [Arguments("from a in Article order by a.title skip 1 take 2 for share select a", "'skip'")]
    [Arguments(
        "from a in Article order by a.title take 2 order by a.words for update select a",
        "page"
    )]
    public async Task A_query_that_cannot_lock_its_rows_is_refused(string body, string why)
    {
        var diagnostics = Diagnose(body);

        await Assert.That(diagnostics[0]).StartsWith("ORM491 ");
        await Assert.That(diagnostics[0]).Contains(why);
    }

    [Test]
    [Arguments(
        "query q() { from a in Article select { a.id, t = (from t in a.tags for update select t.label) } }"
    )]
    [Arguments("mutation m() { delete Article a where a.done for update }")]
    [Arguments("mutation m() { update Article a where a.done for update set { a.words = 1 } }")]
    [Arguments(
        "mutation m() { with x = (delete Article a where a.done for update) delete Tag t where t.label == \"x\" }"
    )]
    public async Task A_lock_inside_parentheses_or_in_a_command_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics[0]).StartsWith("ORM492 ");
    }

    // How many values a column holds is read from the row, as any other of its values is.
    [Test]
    [Arguments("where s.words.Count() > 0 for update select s")]
    [Arguments("let n = s.words.Count() order by n for update select { s.id, n = n }")]
    [Arguments("where s.notes.Count() > 0 for update select s")]
    public async Task The_number_of_values_of_a_column_is_no_aggregate(string body)
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Shelf { id: Int @primary; words: List<String>; notes: Map<String, Int>; }\n"
                + $"query q() {{ from s in Shelf {body} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("for update of x", "'x'")]
    [Arguments("for update of writer", "'writer'")]
    [Arguments("for update of n", "'n'")]
    [Arguments("for update of a, a", "'a'")]
    [Arguments("for update of e", "left join")]
    public async Task A_name_that_cannot_be_locked_is_refused(string clause, string why)
    {
        var diagnostics = Diagnose(
            $"from a in Article left join e in Author on e.name == a.title let n = a.words {clause} select {{ a.id, n = n }}"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM493 ");
        await Assert.That(diagnostics[0]).Contains(why);
    }

    [Test]
    [Arguments("for update")]
    [Arguments("for no key update skip locked")]
    [Arguments("for share nowait")]
    [Arguments("for key share")]
    public async Task A_project_of_SQLite_alone_cannot_lock(string clause)
    {
        var ids = IdsReferencing(
            $"query q() {{ from a in Article {clause} select a }}",
            "Goodb.Provider.Sqlite"
        );

        await Assert.That(ids).IsEquivalentTo(["ORM494"]);
    }

    [Test]
    [Arguments("Goodb.Provider.PostgreSql", "Goodb.Provider.Sqlite")]
    [Arguments("Goodb.Provider.PostgreSql")]
    [Arguments]
    public async Task A_project_that_may_run_on_PostgreSQL_can_lock(params string[] providers)
    {
        var ids = IdsReferencing("query q() { from a in Article for update select a }", providers);

        await Assert.That(ids).IsEmpty();
    }

    // The references of a project change without its files: the units are judged again.
    [Test]
    public async Task A_reference_that_is_added_is_seen_on_the_next_run()
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText(
                "schema/app.goql",
                "module app;\nentity Article { id: Uuid @primary; }\n"
                    + "query q() { from a in Article for update select a }"
            )
        );

        var alone = CSharpCompilation.Create("Tests");

        var withSqlite = alone.AddReferences(
            CSharpCompilation.Create("Goodb.Provider.Sqlite").ToMetadataReference()
        );

        var first = driver.RunGenerators(alone);
        var second = first.RunGenerators(withSqlite);

        await Assert.That(first.GetRunResult().Diagnostics).IsEmpty();

        await Assert
            .That(second.GetRunResult().Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM494"]);
    }

    [Test]
    public async Task The_words_of_the_clause_stay_free_as_names()
    {
        var unit = """
            query q(for: Int, share: Int, of: Int, key: Int, no: Int, locked: Int, nowait: Int, skip: Int) {
              from update in Article
              where update.words == for || update.words == share || update.words == of || update.words == key
              where update.words == no || update.words == locked || update.words == nowait || update.words == skip
              for update of update skip locked
              select update
            }
            """;

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    private static string[] Diagnose(string body) => UnitRun.Diagnostics($"query q() {{ {body} }}");

    private static string[] IdsReferencing(string unit, params string[] assemblies)
    {
        var references = assemblies.Select(x =>
            (MetadataReference)CSharpCompilation.Create(x).ToMetadataReference()
        );

        return
        [
            .. GeneratorTestHarness
                .CreateDriver(
                    new TestAdditionalText(
                        "schema/app.goql",
                        "module app;\nentity Article { id: Uuid @primary; }\n" + unit
                    )
                )
                .RunGenerators(CSharpCompilation.Create("Tests", references: references))
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];
    }
}
