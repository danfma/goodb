using System.Collections.Generic;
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
    [Arguments("lock")]
    [Arguments("lock a")]
    [Arguments("lock a to")]
    [Arguments("lock a to insert")]
    [Arguments("lock a for update")]
    [Arguments("lock to update")]
    [Arguments("lock a. to update")]
    [Arguments("lock a, e to update")]
    [Arguments("lock a to update skip")]
    [Arguments("lock a to update wait")]
    [Arguments("lock a to update nowait skip locked")]
    [Arguments("lock a to update take 1")]
    [Arguments("lock a to update where a.done")]
    [Arguments("lock a to update order by a.title")]
    [Arguments("for")]
    [Arguments("for delete")]
    [Arguments("for no update")]
    [Arguments("for update of")]
    [Arguments("for update of a,")]
    [Arguments("for update skip")]
    public async Task A_clause_that_is_not_well_formed_is_refused(string clause)
    {
        var diagnostics = Diagnose($"from a in Article order by a.title {clause} select a");

        await Assert.That(diagnostics[0]).StartsWith("ORM490 ");
    }

    [Test]
    [Arguments("for update", "'for update' was removed; write 'lock a to delete'")]
    [Arguments("for no key update", "write 'lock a to update'")]
    [Arguments("for share nowait", "write 'lock a to read nowait'")]
    [Arguments("for key share", "write 'lock a to keep'")]
    [Arguments(
        "for update of a, w skip locked",
        "'for update of a, w skip locked' was removed; write 'lock a to delete skip locked' and 'lock w to delete skip locked', each on a line of its own"
    )]
    public async Task The_form_of_before_writes_the_new_lines(string clause, string told)
    {
        var diagnostics = Diagnose($"from a in Article join w in a.writer {clause} select a");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains(told);
    }

    [Test]
    [Arguments("from a in Article lock a to delete select distinct { a.title }", "distinct")]
    [Arguments("from a in Article lock a to delete select { n = count(a.tags) }", "count")]
    [Arguments("from a in Article where count(a.tags) > 0 lock a to delete select a", "'count'")]
    [Arguments(
        "from a in Article where max(from t in a.tags select t.label) == a.title lock a to delete select a",
        "'max'"
    )]
    [Arguments(
        "from a in Article where any(from t in a.tags where count(a.tags) > 1) lock a to delete select a",
        "'count'"
    )]
    [Arguments("from a in Article order by any(a.tags) lock a to delete select a", "'any'")]
    [Arguments(
        "from a in Article lock a to delete select { n = all(from t in a.tags select t.label != a.title) }",
        "'all'"
    )]
    [Arguments("from a in Article let t = any(a.tags); where t lock a to delete select a", "'any'")]
    [Arguments(
        "from a in Article join w in a.writer on any(a.tags) && w.name != a.title lock a to delete select a",
        "'any'"
    )]
    [Arguments(
        "from a in Article where any(a.tags) lock a to delete select distinct { a.title }",
        "distinct"
    )]
    [Arguments(
        "from a in Article where any(a.tags) group a by a.title into g lock a to delete select { g.title }",
        "group"
    )]
    [Arguments("from a in Article let n = count(a.tags); lock a to read select { n = n }", "count")]
    [Arguments(
        "from a in Article order by a.title take 2 where a.done lock a to delete select a",
        "page"
    )]
    [Arguments("from a in Article order by a.title skip 1 lock a to delete select a", "'skip'")]
    [Arguments(
        "from a in Article order by a.title skip 1 take 2 lock a to read select a",
        "'skip'"
    )]
    [Arguments(
        "from a in Article order by a.title take 2 order by a.words lock a to delete select a",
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
        "query q() { from a in Article select { a.id; t = (from t in a.tags lock t to delete select t.label) } }"
    )]
    [Arguments("mutation m() { delete Article a where a.done lock a to delete }")]
    [Arguments(
        "mutation m() { update Article a where a.done lock a to delete set { a.words = 1 } }"
    )]
    [Arguments(
        "query q() { from a in Article select { a.id; t = (from t in a.tags for update select t.label) } }"
    )]
    [Arguments("mutation m() { delete Article a where a.done for update }")]
    [Arguments(
        "mutation m() { with x = (delete Article a where a.done lock a to delete); delete Tag t where t.label == \"x\" }"
    )]
    public async Task A_lock_inside_parentheses_or_in_a_command_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics[0]).StartsWith("ORM492 ");
    }

    // 'any' and 'all' of a 'where' ask about other rows, and the rows that are locked stay those of the tables (#435).
    [Test]
    [Arguments("where any(a.tags)")]
    [Arguments("where !any(a.tags)")]
    [Arguments("where any(from t in Tag where t.label == a.title)")]
    [Arguments("where all(from t in a.tags select t.label != a.title)")]
    [Arguments("where !all(from t in a.tags select t.label != a.title) && a.done")]
    [Arguments(
        "where a.done || any(from t in a.tags where any(from u in a.tags where u.id != t.id))"
    )]
    public async Task A_query_that_asks_any_or_all_in_its_where_locks_its_rows(string where)
    {
        var diagnostics = Diagnose($"from a in Article {where} lock a to delete select a");

        await Assert.That(diagnostics).IsEmpty();
    }

    // A list parameter is no source of a query yet (ORM140), so the query of an 'any' reads it by 'in'.
    [Test]
    [Arguments("where any(from m in Mark where m.id in ids && m.book.id == b.id)")]
    [Arguments("where all(from m in b.marks select m.id not in ids)")]
    public async Task A_list_parameter_is_read_by_the_any_of_a_query_that_locks(string where)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            entity Book { id: Int @primary; marks: Set<Mark> }
            entity Mark { id: Int @primary; book: Book }
            query q(ids: List<Int>) { from b in Book {{where}} lock b to update select b }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // How many values a column holds is read from the row, as any other of its values is.
    [Test]
    [Arguments("where count(s.words) > 0 lock s to delete select s")]
    [Arguments("let n = count(s.words); order by n lock s to delete select { s.id; n = n }")]
    [Arguments("where count(s.notes) > 0 lock s to delete select s")]
    public async Task The_number_of_values_of_a_column_is_no_aggregate(string body)
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Shelf { id: Int @primary; words: List<String>; notes: Map<String, Int> }\n"
                + $"query q() {{ from s in Shelf {body} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // Counting the values of a column inside 'any' or 'all' is still read from its row.
    [Test]
    [Arguments(
        "where any(from t in Shelf where t.id == s.id && count(t.words) > 0) lock s to update select s"
    )]
    [Arguments(
        "where all(from t in Shelf where t.id == s.id select count(t.notes) > 0) lock s to update select s"
    )]
    [Arguments(
        "let w = s.words; where any(from t in Shelf where t.id == s.id && count(w) > 0) lock s to update select s"
    )]
    public async Task The_number_of_values_of_a_column_inside_any_or_all_is_no_aggregate(
        string body
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Shelf { id: Int @primary; words: List<String>; notes: Map<String, Int> }\n"
                + $"query q() {{ from s in Shelf {body} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Counting_a_table_collection_inside_any_still_refuses_the_lock()
    {
        var diagnostics = UnitRun.Diagnostics(
            """
            entity Item { id: Int @primary; shelf: Shelf }
            entity Shelf { id: Int @primary; items: Set<Item> }
            query q() {
              from s in Shelf
              where any(from t in Shelf where t.id == s.id && count(t.items) > 0)
              lock s to update
              select s
            }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM491 ");
    }

    [Test]
    [Arguments("lock x to update", "'x' is no row")]
    [Arguments("lock writer to update", "'writer' is no row")]
    [Arguments("lock n to update", "'n' is no row")]
    [Arguments("lock e to update", "left join")]
    [Arguments("lock e.editor to update", "left join")]
    [Arguments("lock e?.editor to update", "left join")]
    [Arguments("lock a.title to update", "'title' is no reference of 'Piece'")]
    [Arguments("lock a.nothing to update", "'nothing' is no reference of 'Piece'")]
    [Arguments("lock a.tags to update", "'tags' is a collection")]
    [Arguments("lock a.writer.editor to update", "'editor' is optional")]
    [Arguments("lock a.writer.editor.editor to update", "'editor' is optional")]
    [Arguments("lock a to update lock a to keep", "locked twice")]
    [Arguments("lock a.writer to update lock a.writer to update", "locked twice")]
    [Arguments("lock w to update lock a.writer to keep", "it is the row of 'w'")]
    [Arguments("lock a.writer to keep lock w to update", "it is the row of 'a.writer'")]
    [Arguments("lock w to update lock v to keep", "it is the row of 'w'")]
    [Arguments("lock a to update lock same to keep", "it is the row of 'a'")]
    [Arguments("lock same to update lock a to keep", "it is the row of 'same'")]
    [Arguments(
        "lock same.writer to update lock a.writer to keep",
        "it is the row of 'same.writer'"
    )]
    public async Task A_row_that_cannot_be_locked_is_refused(string locks, string why)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            entity Writer { id: Int @primary; name: String; editor: Writer? }
            entity Mark { id: Int @primary; piece: Piece }
            entity Piece { id: Int @primary; title: String; words: Int; writer: Writer; tags: Set<Mark> }
            query q() {
              from a in Piece
              join w in a.writer on w.name != a.title
              join v in a.writer
              join same in Piece on (same.id == a.id)
              left join e in Writer on e.name == a.title
              let n = a.words
              {{locks}}
              select { a.id; n = n }
            }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM493 ");
        await Assert.That(diagnostics[0]).Contains(why);
    }

    // The references of a row that is no longer there are not told too.
    [Test]
    [Arguments("group a by a.title into g lock a.writer to keep select { g.title }")]
    [Arguments("select distinct { a.title }", "lock a.writer to keep")]
    public async Task A_path_adds_nothing_to_why_a_query_cannot_lock(string body, string locks = "")
    {
        var diagnostics = Diagnose($"from a in Article {locks} {body}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM491 ");
    }

    // Two entities may share the columns of a key, and are two rows.
    [Test]
    public async Task A_row_and_the_one_that_has_its_key_in_another_table_are_locked_apart()
    {
        var diagnostics = UnitRun.Diagnostics(
            """
            entity Person { id: Int @primary; name: String }
            entity Badge { id: Int @primary; code: String }
            query q() {
              from p in Person
              join b in Badge on b.id == p.id
              lock p to update
              lock b to keep
              select p
            }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // Only the data could make them one.
    [Test]
    public async Task Two_rows_of_one_entity_are_locked_apart()
    {
        var diagnostics = Diagnose(
            "from a in Article join w in Author on w.name == a.title lock a to update lock w to read lock a.writer to keep select a"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("lock a to delete")]
    [Arguments("lock a to update skip locked")]
    [Arguments("lock a to read nowait")]
    [Arguments("lock a to keep")]
    public async Task A_project_of_SQLite_alone_cannot_lock(string clause)
    {
        var ids = IdsOn("Sqlite", $"query q() {{ from a in Article {clause} select a }}");

        await Assert.That(ids).IsEquivalentTo(["ORM494"]);
    }

    [Test]
    [Arguments("PostgreSql|Sqlite")]
    [Arguments("PostgreSql")]
    public async Task A_project_that_runs_on_PostgreSQL_can_lock_whatever_it_references(
        string databases
    )
    {
        var ids = IdsOn(
            databases,
            "query q() { from a in Article lock a to delete select a }",
            "Goodb.Provider.Sqlite"
        );

        await Assert.That(ids).IsEmpty();
    }

    // The databases of a project change without its files: the units are judged again.
    [Test]
    public async Task A_database_that_is_taken_away_is_seen_on_the_next_run()
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText(
                "schema/app.goql",
                "module app\nentity Article { id: Uuid @primary }\n"
                    + "query q() { from a in Article lock a to delete select a }"
            )
        );

        var compilation = CSharpCompilation.Create("Tests");
        var first = driver.RunGenerators(compilation);

        var second = first
            .WithUpdatedAnalyzerConfigOptions(
                new TestOptionsProvider(new() { [TestOptionsProvider.Databases] = "Sqlite" })
            )
            .RunGenerators(compilation);

        await Assert.That(first.GetRunResult().Diagnostics).IsEmpty();

        await Assert
            .That(second.GetRunResult().Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM494"]);
    }

    [Test]
    public async Task The_words_of_the_clause_stay_free_as_names()
    {
        var unit = """
            entity Work { id: Int @primary; lock: Int; to: Int; delete: Int; update: Int; read: Int; keep: Int; owner: Work }
            query of_parameters(lock: Int, to: Int, delete: Int, update: Int, read: Int, keep: Int, for: Int) {
              from w in Work
              where w.lock == lock && w.to == to && w.read == read && w.keep == keep
              where w.delete == delete || w.update == update || w.id == for
              lock w to read
              select w
            }
            query of_rows() {
              from lock in Work
              join to in Work on to.id == lock.to
              order by lock.keep
              lock lock to delete skip locked
              lock to to update nowait
              lock lock.owner to keep
              select { lock.lock; lock.to; lock.keep; read = to.read }
            }
            """;

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    private static string[] Diagnose(string body) => UnitRun.Diagnostics($"query q() {{ {body} }}");

    private static string[] IdsOn(string databases, string unit, params string[] assemblies)
    {
        var references = assemblies.Select(x =>
            (MetadataReference)CSharpCompilation.Create(x).ToMetadataReference()
        );

        return
        [
            .. GeneratorTestHarness
                .CreateDriver(
                    new Dictionary<string, string> { [TestOptionsProvider.Databases] = databases },
                    new TestAdditionalText(
                        "schema/app.goql",
                        "module app\nentity Article { id: Uuid @primary }\n" + unit
                    )
                )
                .RunGenerators(CSharpCompilation.Create("Tests", references: references))
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];
    }
}
