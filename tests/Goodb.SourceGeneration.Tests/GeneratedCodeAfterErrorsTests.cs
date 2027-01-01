using Goodb.Parity.Tests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A file of a schema with an error generates none of its types, so nothing else that is generated may name one: the
/// error of GoodbQL is told alone, without errors of C# that follow from it (#240).
/// </summary>
public sealed class GeneratedCodeAfterErrorsTests
{
    private const string Pair =
        "entity Pair { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }\n";

    // ORM351: the part is an Int, and the member that would hold it a Long.
    private const string Broken =
        "entity Broken { id: Int @primary; tenant_id: Long; pair: Pair by (tenant_id shared, id) }\n";

    private const string Item = "record Item { name: String; count: Int }\n";

    private const string Order = """
        entity Order {
          id: Int @primary
          code: Int @unique
          name: String
          items: List<Item>(table: "order_items")
        }

        session tenant: Int

        entity Held {
          id: Int @primary
          name: String
          tenant: Int

          rules {
            postgres::policy(tenant == session.tenant)
          }
        }

        """;

    private const string Child =
        "entity Child { id: Int @primary; name: String; order: Order; by_code: Order by (code) }\n";

    private const string Free = "entity Free { id: Int @primary; name: String }\n";

    // One unit for each way in which generated code names a type of the schema.
    private static readonly string[] Units =
    [
        // The entity, whole.
        "query q() { from o in Order select o }",
        "mutation m(id: Int) { delete Order o where o.id == id returning one o }",
        // Its keys, as a parameter, in a result and from an insert.
        "query q(order: Order) { from c in Child where c.order == order select { c.name } }",
        "query q() { from c in Child select { c.order } }",
        "query q() { from c in Child select { c.by_code } }",
        "mutation m() { insert Order o { o.id = 1; o.code = 1; o.name = \"\" } }",
        // A record, as a parameter, in a list, in a collection and as the type of a shape.
        "mutation m(item: Item) { update Free f where f.id == item.count set { f.name = item.name } }",
        "mutation m(items: List<Item>) { insert Free f from x in items { f.id = x.count; f.name = x.name } }",
        "mutation m(items: List<Item>) { update Order o where o.id == 1 set { o.items = items } }",
        "mutation m(item: Item) { update Order o where o.id == 1 set { o.items += item } }",
        "query q() { from f in Free select { f.name; count = f.id } into Schema.App.Item }",
        "query q() { from f in Free select { f.id; xs = (from g in Free select { g.name; count = g.id } into Schema.App.Item) } }",
        "query q() { select { xs = (from g in Free select { g.name; count = g.id } into Schema.App.Item) } }",
        // A collection of a record, read whole and in a shape.
        "query q() { from o in Order select o { id; items } }",
        "query q() { from c in Child select c { id; order: { id; items } } }",
        // The class that knows the policy of a table, in a query that reads plain values alone.
        "query q() { from h in Held select { h.name } }",
        "query q() { from f in Free select { f.name; n = count(from h in Held select h) } }",
    ];

    [Test]
    [MethodDataSource(nameof(EveryUnit))]
    public async Task A_unit_compiles_without_the_error(string unit)
    {
        string[] files = [Pair + Item + Order + Child + Free, unit];

        await Assert.That(Told(files)).IsEmpty();

        await Assert.That(ErrorsOf(files)).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(EveryUnit))]
    public async Task A_unit_of_a_schema_with_an_error_adds_no_error_of_csharp(string unit)
    {
        string[][] layouts =
        [
            [Pair + Item + Order + Child + Free + Broken + unit],
            [Pair + Item + Order + Child + Free + Broken, unit],
            [Item + Broken, Pair + Order + Child + Free, unit],
            [Order + Broken, Pair + Item, Child, Free, unit],
        ];

        foreach (var files in layouts)
        {
            await Assert.That(Told(files)).IsEquivalentTo(["ORM351"]);

            await Assert.That(ErrorsOf(files)).IsEmpty();
        }
    }

    [Test]
    public async Task A_unit_that_reaches_no_type_of_the_file_with_the_error_is_generated()
    {
        const string units = """
            query names() { from f in Free select { f.name } }
            query orders() { from o in Order select o }
            mutation remove(id: Int) { delete Free f where f.id == id }
            mutation add(items: List<Item>) { insert Free f from x in items { f.id = x.count; f.name = x.name } }
            """;

        const string userCode = """
            using Goodb.Abstractions.Sessions;
            using Schema.App;

            public static class Caller
            {
                public static void Call(ISession session)
                {
                    _ = session.Names();
                    _ = session.Remove(1);
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(
            InOneModule([Pair + Item + Order + Broken, Free, units]),
            userCode
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task What_is_wrong_with_a_unit_is_told_beside_the_error_of_its_schema()
    {
        await Assert
            .That(
                Told([
                    Pair + Item + Order + Broken,
                    "query q() { from o in Order select { o.nothing } }",
                ])
            )
            .IsEquivalentTo(["ORM351", "ORM011"]);
    }

    // The key of B is of a file that is left out for the error of a third one, which the first does not reach.
    [Test]
    [Arguments("entity A { id: Int @primary; b: B }")]
    [Arguments("record A { b: B }")]
    public async Task A_file_two_steps_from_the_error_names_no_type_that_is_left_out(string first)
    {
        string[] files =
        [
            first,
            "entity B { id: Int @primary; cs: Set<C> }",
            "entity C { id: Int @primary; b: B }\n" + Pair + Broken,
        ];

        await Assert.That(Told(files)).IsEquivalentTo(["ORM351"]);

        await Assert.That(ErrorsOf(files)).IsEmpty();
    }

    // The class that knows a policy is found by the table, which another entity has wrongly too.
    [Test]
    public async Task A_policy_of_a_file_with_an_error_is_not_asked_about_by_its_table()
    {
        string[] files =
        [
            Pair + Item + Order + Broken,
            """
                @table("held")
                external entity Other { id: Int @primary }

                query q() { from o in Other select { o.id } }
                """,
        ];

        await Assert.That(Told(files)).IsEquivalentTo(["ORM013", "ORM351"]);

        await Assert.That(ErrorsOf(files)).IsEmpty();
    }

    // The generator stopped with an exception, so that the project lost every type and every method.
    [Test]
    public async Task A_write_to_a_refused_collection_does_not_stop_the_generator()
    {
        string[] files =
        [
            "module a\nentity A { id: Int @primary; n: Int; items: List<R>(table: \"a_items\") }",
            "module b\nrecord R { n: Int }",
            "module c\nmutation m(items: List<R>) { update A a where a.id == 1 set { a.items = items } }",
        ];

        var result = Run(files);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM414"]);

        await Assert.That(GeneratedCodeCompilation.Errors(files, string.Empty)).IsEmpty();
    }

    /// <summary>A new diagnostic has a project in the corpus, so it is asked this too (#251).</summary>
    [Test]
    [MethodDataSource(nameof(Rules))]
    public async Task A_project_that_breaks_a_rule_has_no_error_of_csharp(string rule)
    {
        var errors = GeneratedCodeCompilation.Errors(
            [.. CorpusProjects.FilesOf(rule).Select(x => new TestAdditionalText(x.Path, x.Text))],
            GeneratedCodeCompilation.TypesOfTheExamples,
            Reports.OptionsOf(CorpusProjects.SettingsOf(rule))
        );

        await Assert.That(errors).IsEmpty();
    }

    public static IEnumerable<string> EveryUnit() => Units;

    public static IEnumerable<string> Rules() => CorpusProjects.Rules();

    private static IEnumerable<string> Told(string[] files) =>
        Run(InOneModule(files)).Diagnostics.Select(x => x.Id);

    private static IReadOnlyList<Diagnostic> ErrorsOf(string[] files) =>
        GeneratedCodeCompilation.Errors(InOneModule(files), string.Empty);

    private static string[] InOneModule(string[] files) =>
        [.. files.Select(x => "module app\n" + x)];

    private static GeneratorDriverRunResult Run(string[] files) =>
        GeneratorTestHarness
            .CreateUntrackedDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("AfterErrors"))
            .GetRunResult();
}
