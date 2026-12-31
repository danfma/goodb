using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@materialized</c> over a <c>view</c>: its <c>rules</c>, what makes it, and what is refused (099).</summary>
public sealed class MaterializedViewTests
{
    private const string Policed = """
        session tenant: Uuid
        entity Note {
          id: Int @primary
          tenant: Uuid
          text: String
          rules { postgres::policy(tenant == session::tenant) }
        }
        """;

    [Test]
    [Arguments("")]
    [Arguments("rules { primary(title) }")]
    [Arguments("rules { unique(title, writer) }")]
    [Arguments("rules { unique(title, where: words > 3) }")]
    [Arguments("rules { index(words desc, title); index(writer) }")]
    [Arguments("rules { postgres::index(title, using: \"hash\") }")]
    [Arguments("rules { postgres::index(title, include: words) }")]
    [Arguments("rules { primary(title, name: \"titles_key\")\n index(words, name: \"by_words\") }")]
    public async Task It_takes_a_key_and_indexes(string rules)
    {
        var said = UnitRun.Diagnostics(
            $"@materialized view Read {{ from a in Article select {{ a.title; a.words; a.writer }} {rules} }}\n"
                + "query q() { from r in Read where r.writer.name == \"x\" select r }"
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    [Arguments("primary(name)", "ORM", "name")]
    [Arguments("primary(rating)", "ORM688", "'rating', which may be missing")]
    [Arguments("primary(title); primary(words)", "ORM", "primary")]
    [Arguments("check(words > 3)", "ORM688", "'check' is no rule of a materialized view")]
    [Arguments(
        "postgres::policy(words > 3)",
        "ORM688",
        "'policy' is no rule of a materialized view, which takes 'primary', 'unique' and 'index'"
    )]
    [Arguments("", "ORM622", "Read")]
    [Arguments("index(words, name: \"article\")", "ORM032", "article")]
    [Arguments("index(words, name: \"same\"); index(title, name: \"same\")", "ORM032", "same")]
    public async Task What_its_rules_cannot_hold_is_an_error(
        string rules,
        string id,
        string expected
    )
    {
        var said = UnitRun.Diagnostics(
            $"@materialized view Read {{ from a in Article select {{ a.title; a.words; a.rating }} rules {{ {rules} }} }}"
        );

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith(id).And.Contains(expected);
    }

    [Test]
    public async Task Rules_need_the_annotation()
    {
        var said = UnitRun.Diagnostics(
            "view Read { from a in Article select { a.title } rules { primary(title) } }"
        );

        await Assert.That(said).HasSingleItem();

        await Assert
            .That(said[0])
            .StartsWith("ORM688")
            .And.Contains(
                "View 'Read' has 'rules', which only a materialized view takes; write '@materialized' before it, or remove them"
            );
    }

    [Test]
    [Arguments("@materialized external view Read { title: String }")]
    [Arguments("@materialized entity Read { id: Int @primary }")]
    [Arguments("@materialized(\"x\") view Read { from a in Article select { a.title } }")]
    [Arguments("@materialized @materialized view Read { from a in Article select { a.title } }")]
    public async Task It_stands_once_on_a_view_of_the_project(string declared)
    {
        var said = UnitRun.Diagnostics(declared);

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).Contains("@materialized");
    }

    [Test]
    [Arguments("@materialized view Read { from n in Note select { n.text } }")]
    [Arguments(
        "view Card { from n in Note select { n.text } } @materialized view Read { from c in Card select { c.text } }"
    )]
    [Arguments(
        "view Card { from n in Note select { n.text } } view Brief { from c in Card select { c.text } } @materialized view Read { from b in Brief select { b.text } }"
    )]
    [Arguments(
        "@materialized view Read { from a in Article select { a.title; n = count(from n in Note) } }"
    )]
    public async Task One_over_a_table_with_a_policy_is_an_error(string views)
    {
        var said = UnitRun.Diagnostics(
            $"{Policed}\n{views}\nquery q() {{ from r in Read select r }}"
        );

        await Assert.That(said).HasSingleItem();

        await Assert
            .That(said[0])
            .IsEqualTo(
                "ORM688 'Read': 'Read' is materialized and reads 'app.Note', which has a policy: a materialized view has no row security and would show the rows of every tenant; remove '@materialized'"
            );
    }

    [Test]
    [Arguments(
        "@materialized view Read { from a in Article where a.created < std::now() select { a.title } }"
    )]
    [Arguments(
        "@materialized view Read { from a in Article select { a.title; late = count(from t in Tag where t.article.created < std::now()) } }"
    )]
    [Arguments(
        "view Past { from a in Article where a.created < std::now() select { a.title } } @materialized view Read { from p in Past select { p.title } }"
    )]
    public async Task One_that_reads_the_time_is_an_error(string views)
    {
        var said = UnitRun.Diagnostics(views);

        await Assert.That(said).HasSingleItem();

        await Assert
            .That(said[0])
            .StartsWith("ORM688 '")
            .And.Contains(
                "'Read' is materialized and reads 'std::now()', which would stand still until the next 'refresh'; compare with it in the query that reads the view"
            );
    }

    [Test]
    public async Task It_is_made_with_its_rows_and_its_indexes()
    {
        var source = UnitRun.Generated(
            """
            @materialized
            view Read {
              from a in Article
              select { a.title; a.words }

              rules {
                primary(title)
                index(words desc)
              }
            }
            """
        );

        await Assert
            .That(source)
            .Contains(
                "CREATE MATERIALIZED VIEW \"app\".\"read\" (\"title\", \"words\") AS SELECT "
            );

        await Assert
            .That(source)
            .Contains(
                " WITH DATA; CREATE UNIQUE INDEX \"read_pkey\" ON \"app\".\"read\" (\"title\"); CREATE INDEX \"read_words_idx\" ON \"app\".\"read\" (\"words\" DESC"
            );

        await Assert.That(source).Contains("relkind = 'm'");

        await Assert
            .That(source)
            .Contains("CREATE VIEW \"app.read\" (\"title\", \"words\") AS SELECT ");

        await Assert.That(source).DoesNotContain("ReadKey");
    }

    // What the build cannot know is asked of the database, in front of what makes the view.
    [Test]
    [Arguments("external view Other { title: String }")]
    [Arguments("external entity Other { id: Int @primary; title: String }")]
    public async Task One_over_what_another_makes_asks_for_row_level_security(string other)
    {
        var source = UnitRun.Generated(
            $"{other} view Between {{ from o in Other select {{ o.title }} }} @materialized view Read {{ from b in Between select {{ b.title }} }}"
        );

        await Assert.That(source).Contains("relrowsecurity");
        await Assert.That(source).Contains("ORM699");
    }

    // The migrations follow no function that the index of a view calls (101).
    [Test]
    [Arguments("index")]
    [Arguments("unique")]
    public async Task Its_rules_call_no_function(string rule)
    {
        var said = UnitRun.Diagnostics(
            "function lower(value: String): String = \"lower\"; entity Note { id: Int @primary; title: String } "
                + $"@materialized view Read {{ from n in Note select {{ n.title }} rules {{ {rule}(lower(title)) }} }}"
        );

        await Assert.That(said).HasSingleItem();

        await Assert
            .That(said[0])
            .IsEqualTo(
                "ORM688 'lower': The 'rules' of 'Read' call 'lower(title)', and those of a materialized view name its members alone; give the call a name in its 'select', and index that member"
            );
    }

    [Test]
    public async Task What_its_query_calls_is_indexed_by_its_member()
    {
        const string views =
            "function lower(value: String): String = \"lower\"; entity Note { id: Int @primary; title: String } "
            + "@materialized view Read { from n in Note select { low = lower(n.title) } rules { index(low) } }";

        await Assert.That(UnitRun.Diagnostics(views)).IsEmpty();
        await Assert.That(UnitRun.Generated(views)).Contains("CREATE INDEX \"read_low_idx\"");
    }

    // A name means what its own module declares, a view too, before an entity of another module.
    [Test]
    [Arguments("Open", 0)]
    [Arguments("store.Sale", 1)]
    public async Task The_policy_is_that_of_what_the_name_means(string read, int refusals)
    {
        const string store = """
            module store
            session shop: Int
            entity Open { id: Int @primary }
            entity Sale { id: Int @primary; shop: Int; rules { postgres::policy(shop == session::shop) } }
            entity Kept { id: Int @primary }
            """;

        var app = $$"""
            module app
            view Sale { from x in {{read}} select { x.id } }
            @materialized view Kept { from s in Sale select { s.id } }
            mutation again() { refresh Kept }
            """;

        var said = GeneratorTestHarness
            .CreateUntrackedDriver([
                new TestAdditionalText("schema/store.goql", store),
                new TestAdditionalText("schema/app.goql", app),
            ])
            .RunGenerators(CSharpCompilation.Create("Named"))
            .GetRunResult()
            .Diagnostics.Select(x => x.Id)
            .ToList();

        await Assert
            .That(string.Join(", ", said))
            .IsEqualTo(string.Join(", ", Enumerable.Repeat("ORM688", refusals)));
    }

    [Test]
    public async Task Materialized_stays_a_name()
    {
        var said = UnitRun.Diagnostics(
            "entity Stock { id: Int @primary; materialized: Bool } query materialized() { from s in Stock where s.materialized select s }"
        );

        await Assert.That(said).IsEmpty();
    }
}
