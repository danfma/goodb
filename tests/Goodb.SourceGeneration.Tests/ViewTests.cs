using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>view</c>: what it takes, what may be done with one, and what is refused (099).</summary>
public sealed class ViewTests
{
    private const string Titles =
        "view Titles { from a in Article select { a.title; writer = a.writer.name } }";

    [Test]
    [Arguments("from a in Article select { a.title; a.words }")]
    [Arguments("from a in Article select a { title; words }")]
    [Arguments("from a in Article where a.words > 3 && a.title == \"x\" select { a.title }")]
    [Arguments("from a in Article select { a.title; a.writer; a.editor }")]
    [Arguments(
        "from a in Article join w in Author on a.writer.id == w.id select { a.title; w.name }"
    )]
    [Arguments("from a in Article order by a.words take 3 select { a.title }")]
    [Arguments("from a in Article order by a.words pick 1 per a.writer select { a.title }")]
    [Arguments("from a in Article where a.created < now() select { a.title }")]
    [Arguments("from a in Article select distinct { a.title }")]
    [Arguments(
        "from a in Article group a by a.writer into g select { g.writer; total = sum(from a in g select a.price) }"
    )]
    public async Task Its_body_is_a_query(string body)
    {
        await Assert.That(UnitRun.Diagnostics($"view Read {{ {body} }}")).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from t in Titles where t.title == \"x\" select t }")]
    [Arguments("stream query q() { from t in Titles select t }")]
    [Arguments("query q() { from t in Titles select { t.title } }")]
    [Arguments(
        "query q() { from a in Article join t in Titles on t.title == a.title select { a.id; t.writer } }"
    )]
    [Arguments(
        "query q() { from a in Article select { a.id; n = count(from t in Titles where t.title == a.title) } }"
    )]
    [Arguments("view Brief { from t in Titles where length(t.title) < 9 select { t.title } }")]
    public async Task It_is_read_where_an_entity_is(string reader)
    {
        await Assert.That(UnitRun.Diagnostics($"{Titles}\n{reader}")).IsEmpty();
        await Assert.That(UnitRun.Diagnostics($"{reader}\n{Titles}")).IsEmpty();
    }

    [Test]
    public async Task A_reference_of_it_is_followed()
    {
        var said = UnitRun.Diagnostics(
            """
            view Written { from a in Article select { a.title; a.writer; a.editor } }
            query q() { from w in Written where w.writer.name == "x" select { w.title; by = w.editor.name } }
            """
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    public async Task A_member_that_it_has_not_is_said()
    {
        var said = UnitRun.Diagnostics(
            $"{Titles}\nquery q() {{ from t in Titles select {{ t.words }} }}"
        );

        await Assert
            .That(said.Single())
            .StartsWith("ORM")
            .And.Contains("words")
            .And.Contains("Titles");
    }

    [Test]
    [Arguments("from a in Article select a", "'a', which is no column")]
    [Arguments(
        "from a in Article select { a.title; by = (from w in Author select w.name) }",
        "'by', which is no column"
    )]
    [Arguments(
        "from a in Article select a { title; writer: { name } }",
        "'writer', which is no column"
    )]
    [Arguments(
        "from a in Article order by a.title select { a.title }",
        "an 'order by' that nothing keeps"
    )]
    [Arguments(
        "from a in Article order by a.title skip 1 select { a.title }",
        "an 'order by' that nothing keeps"
    )]
    [Arguments(
        "from a in Article where a.id == session.tenant select { a.title }",
        "reads 'session.tenant'"
    )]
    [Arguments("from r in Read select { r.title }", "View 'Read' reads itself")]
    [Arguments(
        "from a in Article select { a.title } rules { primary(title) }",
        "'rules', which only a materialized view takes"
    )]
    [Arguments("from a in Article select { a.title } into Mine", "'into'")]
    [Arguments("from a in Article lock a to delete select { a.title }", "locks rows")]
    public async Task What_a_view_cannot_be_is_an_error(string body, string expected)
    {
        var said = UnitRun.Diagnostics($"session tenant: Uuid\nview Read {{ {body} }}");

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM688").And.Contains(expected);
    }

    [Test]
    public async Task Views_that_read_each_other_are_an_error()
    {
        var said = UnitRun.Diagnostics(
            """
            view First { from s in Second select { s.title } }
            view Second { from f in First select { f.title } }
            query q() { from f in First select f }
            """
        );

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .IsEqualTo("ORM688 'First': View 'First' reads itself, through Second");
    }

    [Test]
    public async Task It_takes_no_parameters()
    {
        var said = UnitRun.Diagnostics(
            "view Recent(since: DateTime) { from a in Article select { a.title } }"
        );

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .StartsWith("ORM001")
            .And.Contains(
                "a view takes no parameters; write a query that reads the view and filters it"
            );
    }

    [Test]
    [Arguments("mutation m() { insert Titles t { t.title = \"x\" } }")]
    [Arguments("mutation m() { update Titles t where t.title == \"x\" set { t.title = \"y\" } }")]
    [Arguments("mutation m() { delete Titles t where t.title == \"x\" }")]
    public async Task It_is_never_written(string mutation)
    {
        var said = UnitRun.Diagnostics($"{Titles}\n{mutation}");

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .IsEqualTo(
                "ORM689 'Titles': 'Titles' is a view, which is read and never written; write to the entities that it reads: app.Article, app.Author"
            );
    }

    [Test]
    public async Task Its_rows_are_not_locked()
    {
        var said = UnitRun.Diagnostics(
            $"{Titles}\nquery q() {{ from t in Titles lock t to delete select t }}"
        );

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .StartsWith("ORM491")
            .And.Contains("'Titles' is a view; lock the rows of the entities that it reads");
    }

    [Test]
    public async Task No_reference_leads_to_it()
    {
        var said = UnitRun.Diagnostics(
            $"{Titles}\nentity Note {{ id: Int @primary; about: Titles }}"
        );

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .IsEqualTo(
                "ORM689 'Titles': Reference 'about' targets 'Titles', a view, and no foreign key refers to one; keep the value and join the view in a query"
            );
    }

    [Test]
    [Arguments(
        "entity Note { id: Int @primary; seen: List<Titles> }",
        "Reference 'seen' targets 'Titles', a view"
    )]
    [Arguments(
        "entity Note { id: Int @primary; seen: List<Titles>(table: \"seen\") }",
        "Collection 'seen' holds 'Titles', a view"
    )]
    [Arguments("record Note { about: Titles }", "Reference 'about' targets 'Titles', a view")]
    public async Task No_collection_and_no_record_holds_one(string declared, string expected)
    {
        var said = UnitRun.Diagnostics($"{Titles}\n{declared}");

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM689").And.Contains(expected);
    }

    [Test]
    [Arguments("view Article { from w in Author select { w.name } }", "ORM013")]
    [Arguments(
        "view Twice { from w in Author select { w.name } } view Twice { from w in Author select { w.name } }",
        "ORM013"
    )]
    [Arguments("@table(\"author\") view Other { from a in Article select { a.title } }", "ORM013")]
    public async Task Its_name_is_that_of_one_thing(string declared, string id)
    {
        var said = UnitRun.DiagnosticIds(declared);

        await Assert.That(said).Contains(id);
    }

    [Test]
    public async Task It_takes_a_name_of_the_database_and_no_other_annotation()
    {
        var named = UnitRun.Diagnostics(
            "@table(\"titles_v\", schema: \"read\") view Named { from a in Article select { a.title } }"
        );

        var refused = UnitRun.Diagnostics(
            "@unique view Named { from a in Article select { a.title } }"
        );

        await Assert.That(named).IsEmpty();
        await Assert
            .That(refused.Single())
            .Contains(
                "'@unique' does not go on a view, which takes '@table(\"…\")' and '@materialized'"
            );
    }

    // 095: with one database the SQL is a constant beside a refusal of the others, and with two each has a file.
    [Test]
    [Arguments("PostgreSql", true)]
    [Arguments("PostgreSql;Sqlite", false)]
    public async Task What_creates_it_has_the_SQL_of_the_databases_of_the_project(
        string databases,
        bool isAlone
    )
    {
        const string text =
            "module app\nentity A { id: Int @primary }\nview B { from a in A select { a.id } }";

        var driver = GeneratorTestHarness.CreateUntrackedDriver(
            new Dictionary<string, string> { [TestOptionsProvider.Databases] = databases },
            new TestAdditionalText("schema/app.goql", text)
        );

        var binding = driver
            .RunGenerators(CSharpCompilation.Create("Views"))
            .GetRunResult()
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains("class BBinding :"));

        await Assert.That(binding.Contains("CREATE VIEW")).IsEqualTo(isAlone);
        await Assert.That(binding.Contains("(GoodbDatabases)")).IsEqualTo(isAlone);
    }

    [Test]
    public async Task View_stays_a_name()
    {
        var said = UnitRun.Diagnostics(
            """
            entity Page { id: Int @primary; view: String }
            query view(view: String) { from view in Page where view.view == :view select view }
            """.Replace(":view", "\"x\"", System.StringComparison.Ordinal)
        );

        await Assert
            .That(said.Where(x => !x.Contains("'view'", System.StringComparison.Ordinal)))
            .IsEmpty();
    }

    private const string ViewShop = """
        module a
        entity Stall { id: Int @primary }
        view Shop { from s in Stall select { s.id } }
        """;

    private const string ExternalViewShop = """
        module a
        external view Shop { id: Int }
        """;

    private const string EntityShop = "module b\nentity Shop { id: Int @primary }";

    // 049: the module of the file comes first, also for a view, which no reference leads to.
    [Test]
    [Arguments(ViewShop)]
    [Arguments(ExternalViewShop)]
    public async Task A_name_of_its_module_that_is_a_view_is_not_looked_for_in_another(string view)
    {
        var said = ProjectDiagnostics(
            view,
            "module a\nentity Note { id: Int @primary; shop: Shop }",
            EntityShop
        );

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM689").And.Contains("targets 'Shop', a view");
    }

    [Test]
    [Arguments(ViewShop)]
    [Arguments(ExternalViewShop)]
    public async Task A_view_and_an_entity_of_two_other_modules_are_ambiguous(string view)
    {
        var said = ProjectDiagnostics(
            view,
            EntityShop,
            "module c\nentity Note { id: Int @primary; shop: Shop }"
        );

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM043");
    }

    // The entity of the module is the one that is meant, whatever another module reads under its name.
    [Test]
    [Arguments(ViewShop)]
    [Arguments(ExternalViewShop)]
    public async Task A_view_of_another_module_is_not_meant_by_an_element(string view)
    {
        var said = ProjectDiagnostics(
            view,
            EntityShop + "\nentity Note { id: Int @primary; seen: List<Shop>(table: \"seen\") }"
        );

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).DoesNotStartWith("ORM689");
    }

    // The module that is written says what is meant, whatever the module of the file has of the name.
    [Test]
    [MethodDataSource(nameof(QualifiedViews))]
    public async Task A_view_that_is_named_with_its_module_is_told_to_be_one(
        string view,
        string module,
        string declaration
    )
    {
        var said = ProjectDiagnostics(
            view.Replace("module a", "module b", System.StringComparison.Ordinal),
            "module a\nentity Shop { id: Int @primary }",
            $"module {module}\n{declaration}"
        );

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM689").And.Contains("a view");
    }

    public static IEnumerable<(string, string, string)> QualifiedViews() =>
        from view in BothViews
        from module in BothModules
        from declaration in ReferringDeclarations
        select (view, module, declaration);

    private static readonly string[] BothViews = [ViewShop, ExternalViewShop];
    private static readonly string[] BothModules = ["a", "c"];

    private static readonly string[] ReferringDeclarations =
    [
        "entity Note { id: Int @primary; shop: b.Shop }",
        "record Card { shop: b.Shop }",
    ];

    private static string[] ProjectDiagnostics(params string[] files) =>
        [
            .. GeneratorTestHarness
                .CreateDriver([
                    .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
                ])
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];
}
