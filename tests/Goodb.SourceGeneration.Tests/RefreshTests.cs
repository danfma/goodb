using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>refresh</c> of a materialized view, alone and among the commands of a mutation (099).</summary>
public sealed class RefreshTests
{
    private const string Views = """
        @materialized view Read {
          from a in Article select { a.title; a.words; a.price }
          rules { unique(title, where: words > 3); index(words) }
        }
        @materialized view Keyed { from a in Article select { a.title; a.words } rules { primary(title) } }
        @materialized view Whole { from a in Article select { a.title; a.words } rules { unique(title, words) } }
        view Plain { from a in Article select { a.title } }
        external view Legacy { title: String }

        """;

    private const string Tag =
        "mutation m(id: Uuid) { insert Tag t { t.id = id; t.label = \"a\"; t.article.id = id }\n";

    [Test]
    [Arguments("refresh Read")]
    [Arguments("refresh Keyed concurrently")]
    [Arguments("refresh Whole concurrently")]
    [Arguments("refresh app.Read; refresh Keyed")]
    [Arguments("atomic { refresh Read\n refresh Keyed concurrently }")]
    public async Task Alone_it_gives_nothing(string body)
    {
        var units = $"{Views}mutation m() {{ {body} }}";

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();

        await Assert
            .That(UnitRun.Generated(units))
            .Contains("public static async global::System.Threading.Tasks.ValueTask M(")
            .Or.Contains("public async global::System.Threading.Tasks.ValueTask M(");
    }

    [Test]
    public async Task It_is_sent_to_PostgreSQL_alone()
    {
        var generated = UnitRun.Generated(
            $"{Views}mutation m() {{ refresh Read }}\nmutation n() {{ refresh Keyed concurrently }}"
        );

        await Assert
            .That(generated)
            .Contains("REFRESH MATERIALIZED VIEW \"app\".\"read\"")
            .And.Contains("REFRESH MATERIALIZED VIEW CONCURRENTLY \"app\".\"keyed\"")
            .And.Contains(".Dialect == global::Goodb.Abstractions.Providers.DialectId.PostgreSql)");
    }

    // What the mutation gives is of the command before it, whether it is counted or returned.
    [Test]
    [Arguments("refresh Read }", "ValueTask<int> M(")]
    [Arguments("refresh Read\n refresh Keyed }", "ValueTask<int> M(")]
    public async Task After_another_command_it_changes_nothing_of_the_result(
        string rest,
        string signature
    )
    {
        var units = Views + Tag + rest;

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();
        await Assert.That(UnitRun.Generated(units)).Contains(signature);
    }

    [Test]
    public async Task What_the_command_before_it_returns_is_returned()
    {
        var units =
            $"{Views}mutation m(id: Uuid) {{ delete Tag t where t.id == id returning one t.label\n refresh Read }}";

        await Assert.That(UnitRun.Diagnostics(units)).IsEmpty();
        await Assert.That(UnitRun.Generated(units)).Contains("ValueTask<string?> M(");
    }

    [Test]
    [Arguments(
        "refresh Plain",
        "ORM697 'Plain': 'Plain' is not materialized, so its rows are always the present ones; remove the 'refresh'"
    )]
    [Arguments(
        "refresh Article",
        "ORM697 'Article': 'Article' is not materialized, so its rows are always the present ones; remove the 'refresh'"
    )]
    [Arguments(
        "refresh Legacy",
        "ORM697 'Legacy': 'Legacy' is an external view, which is refreshed"
    )]
    [Arguments(
        "refresh Read concurrently",
        "ORM697 'concurrently': 'refresh Read concurrently' needs a 'primary' or a 'unique' without 'where:' in the 'rules' of 'Read'; add one, or remove 'concurrently'"
    )]
    [Arguments(
        "delete Tag t where t.label == \"a\"; refresh Plain",
        "ORM697 'Plain': 'Plain' is not materialized"
    )]
    [Arguments("refresh Plain; refresh Read", "ORM697 'Plain': 'Plain' is not materialized")]
    [Arguments("refresh Missing", "ORM010 'Missing'")]
    [Arguments("delete Tag t where t.label == \"a\"; refresh Missing", "ORM010 'Missing'")]
    [Arguments(
        "with n = (refresh Read)\n delete Tag t where t.label == \"a\"",
        "ORM697 'Read': 'refresh Read' gives nothing that 'n' could hold; write it without 'with'"
    )]
    [Arguments(
        "with n = atomic { refresh Read }\n delete Tag t where t.label == \"a\"",
        "ORM697 'Read': 'refresh Read' gives nothing that 'n' could hold"
    )]
    [Arguments(
        "with n = (delete Tag t where t.label == \"a\" returning one t.label)\n refresh Read",
        "ORM697 'Read': nothing uses 'n'"
    )]
    [Arguments("insert Read r { r.words = 1 }", "ORM689 'Read'")]
    [Arguments("refresh", "ORM001 '}'")]
    [Arguments("refresh Read r", "ORM001 'r'")]
    [Arguments("refresh Read concurrently where 1 == 1", "ORM001 'where'")]
    [Arguments("delete Tag t where t.label == \"a\" refresh Read", "ORM655")]
    public async Task What_cannot_be_refreshed_is_an_error(string body, string expected)
    {
        var said = UnitRun.Diagnostics($"{Views}mutation m() {{ {body} }}");

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith(expected);
    }

    // The last command of the block gives the value, and a 'refresh' after it gives none.
    [Test]
    public async Task A_bound_block_may_end_in_one()
    {
        var said = UnitRun.Diagnostics(
            $$"""
            {{Views}}mutation m(id: Uuid, article: Uuid) {
              with label = atomic {
                delete Tag t where t.id == id returning one t.label
                refresh Read
              }
              insert Tag t { t.id = id; t.label = label; t.article.id = article }
            }
            """
        );

        await Assert
            .That(said.Where(x => !x.StartsWith("ORM585", StringComparison.Ordinal)))
            .IsEmpty();
    }

    // One that fails leaves what was written before it, unless both travel together.
    [Test]
    public async Task It_counts_among_what_may_stay_half_written()
    {
        const string several = """
            record NewTag { id: Uuid; label: String; article: Uuid }
            mutation m(rows: List<NewTag>) {
              insert Tag t from x in rows { t.id = x.id; t.label = x.label; t.article.id = x.article } returning t.id

            """;

        await Assert.That(UnitRun.DiagnosticIds($"{Views}{Tag}refresh Read }}")).IsEmpty();

        await Assert
            .That(UnitRun.Diagnostics($"{Views}{several}refresh Read }}"))
            .HasSingleItem()
            .And.Contains(x => x.StartsWith("ORM585", StringComparison.Ordinal));
    }

    // Each shape that a method of it takes, on each database: none awaits nothing (CS1998), and SQLite is sent nothing.
    [Test]
    [MatrixDataSource]
    public async Task What_is_generated_compiles_for_every_database(
        [Matrix("PostgreSql", "Sqlite", "PostgreSql|Sqlite")] string databases,
        [Matrix(
            "refresh Kept",
            "refresh Kept; refresh Kept concurrently",
            "atomic { refresh Kept }",
            "atomic { refresh Kept; delete Job j where j.id == id }; refresh Kept",
            "delete Job j where j.id == id; refresh Kept",
            "delete Job j where j.id == id returning one j; refresh Kept; refresh Kept concurrently",
            "refresh Kept; delete Job j where j.id == id",
            "with n = (delete Job j where j.id == id returning one j.words); refresh Kept; update Job j where j.id == 1 set { j.words = n }; refresh Kept",
            "insert Job j from x in rows { j.id = x.id; j.words = x.words } returning j.id; refresh Kept"
        )]
            string body
    )
    {
        var schema = new TestAdditionalText(
            "schema/app.goql",
            $$"""
            module app
            entity Job { id: Int @primary; words: Int }
            record NewJob { id: Int; words: Int }
            @materialized view Kept { from j in Job select { j.id; j.words } rules { primary(id) } }
            mutation m({{(
                body.Contains("rows", StringComparison.Ordinal) ? "rows: List<NewJob>"
                : body.Contains("== id", StringComparison.Ordinal) ? "id: Int"
                : ""
            )}}) { {{body}} }
            """
        );

        var properties = new Dictionary<string, string>
        {
            [TestOptionsProvider.Databases] = databases,
        };

        var errors = GeneratedCodeCompilation.Errors(
            [schema],
            string.Empty,
            properties,
            ["CS1998"]
        );

        var generated = string.Join(
            "\n",
            GeneratorTestHarness
                .CreateDriver(properties, schema)
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();

        await Assert
            .That(generated.Contains("REFRESH MATERIALIZED", StringComparison.Ordinal))
            .IsEqualTo(databases != "Sqlite");
    }

    [Test]
    public async Task Its_words_are_names_everywhere_else()
    {
        var said = UnitRun.Diagnostics(
            """
            entity Job { id: Int @primary; refresh: String; concurrently: Bool; view: Int; materialized: Int }
            @materialized view Kept { from refresh in Job select { refresh.refresh; refresh.concurrently; refresh.view; refresh.materialized } }
            query refresh(concurrently: Bool) { from refresh in Job where refresh.concurrently == concurrently select refresh }
            mutation concurrently(refresh: String) {
              update Job view where view.view == 1 set { view.refresh = refresh }
              refresh Kept
            }
            mutation materialized(view: Int) { delete Job refresh where refresh.view == view; refresh Kept }
            """
        );

        await Assert.That(said).IsEmpty();
    }
}
