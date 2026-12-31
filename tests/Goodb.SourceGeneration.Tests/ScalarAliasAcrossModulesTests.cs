using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A scalar extending an alias of another module (or qualified by its own module) resolves identically for entities,
/// sessions, and units, and no unit is ever abandoned without an error in the project (issue #118).
/// </summary>
public sealed class ScalarAliasAcrossModulesTests
{
    // In a file without an error, as a unit over an entity of a file with one is left out for that alone (#240).
    private const string Whole = "module app;\nentity Whole {\n  id: Int @primary;\n}";

    [Test]
    [Arguments("platform.Text")]
    [Arguments("Text")]
    public async Task Scalar_extending_alias_of_another_module_generates_entity_and_units(
        string writtenBase
    )
    {
        const string platform = """
            module platform;

            alias Text = String;
            """;

        var app = $$"""
            module app;

            scalar Code extending {{writtenBase}};

            entity E {
              id: Int @primary;
              code: Code;
            }

            query by_code(code: Code) {
              from e in E
              where e.code == code
              select e
            }

            query by_codes(codes: List<Code>) {
              from e in E
              where e.code in codes
              select e
            }

            query all_e() {
              from e in E
              select e
            }

            mutation set_code(id: Int, code: Code) {
              update E e
              where e.id == id
              set {
                e.code = code
              }
            }
            """;

        var result = Run(("schema/platform.goql", platform), ("schema/app.goql", app));
        var generated = string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(generated).Contains("public required string Code");
        await Assert.That(generated).Contains("ByCode(");
        await Assert.That(generated).Contains("string code");
        await Assert.That(generated).Contains("ByCodes(");
        await Assert.That(generated).Contains("AllE(");
        await Assert.That(generated).Contains("SetCode(");

        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText("schema/platform.goql", platform),
                new TestAdditionalText("schema/app.goql", app),
            ],
            """
            namespace Use
            {
                using Schema.App;

                public static class Uses
                {
                    public static async System.Threading.Tasks.Task Check(Goodb.Abstractions.Sessions.ISession session)
                    {
                        var rows = await session.ByCode("A");
                        var list = await session.ByCodes(["A"]);
                        var all = await session.AllE();
                        await session.SetCode(1, "B");
                        _ = (rows, list, all);
                    }
                }
            }
            """
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task Scalar_extending_same_module_qualified_alias_and_chained_cross_module_alias_generate_units()
    {
        const string root = """
            module root;

            alias RawText = String(10);
            """;

        const string platform = """
            module platform;

            alias Text = root.RawText;
            """;

        const string app = """
            module app;

            alias LocalText = String;
            scalar LocalCode extending app.LocalText;
            scalar ChainedCode extending platform.Text;

            entity E {
              id: Int @primary;
              local_code: LocalCode;
              chained_code: ChainedCode;
            }

            query by_both(local_code: LocalCode, chained_code: ChainedCode) {
              from e in E
              where e.local_code == local_code && e.chained_code == chained_code
              select e
            }
            """;

        const string consumer = """
            module consumer;

            entity Item {
              id: Int @primary;
              code: app.ChainedCode;
            }

            query by_item_code(code: app.ChainedCode) {
              from i in Item
              where i.code == code
              select i
            }
            """;

        var result = Run(
            ("schema/root.goql", root),
            ("schema/platform.goql", platform),
            ("schema/app.goql", app),
            ("schema/consumer.goql", consumer)
        );

        var generated = string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(generated).Contains("ByBoth(");
        await Assert.That(generated).Contains("ByItemCode(");
    }

    [Test]
    public async Task Scalar_extending_cross_module_alias_or_sized_base_keeps_csharp_type_and_session_type()
    {
        const string platform = """
            module platform;

            alias Text = String;
            """;

        const string types = """
            module app;

            scalar Code extending platform.Text @csharp("Domain.Code");
            scalar SizedCode extending String(10) @csharp("Domain.SizedCode");
            """;

        const string session = """
            module app;

            session current_code: Code;

            entity E {
              id: Int @primary;
              code: Code;
              sized: SizedCode;
            }

            query by_codes(code: Code, sized: SizedCode) {
              from e in E
              where e.code == code && e.sized == sized
              select e
            }
            """;

        var result = Run(
            ("schema/platform.goql", platform),
            ("schema/types.goql", types),
            ("schema/session.goql", session)
        );

        var generated = string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(generated).Contains("ByCodes(");
        await Assert.That(generated).Contains("global::Domain.Code code");
        await Assert.That(generated).Contains("global::Domain.SizedCode sized");
        await Assert.That(generated).Contains("global::Domain.Code CurrentCode");
    }

    [Test]
    [Arguments(
        "module platform;\nalias Broken = Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: platform.Broken) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM320"
    )]
    [Arguments(
        "module app;\nalias Broken = Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: List<Broken>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM320"
    )]
    [Arguments(
        "module app;\nalias Broken = Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Set<Broken>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM320"
    )]
    [Arguments(
        "module app;\nalias Broken = Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped() {\n  from x in Broken\n  select x\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM320"
    )]
    [Arguments(
        "module one;\nalias A = two.B;",
        "module two;\nalias B = one.A;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: B) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM321"
    )]
    [Arguments(
        "module app;\nalias Bad = String?;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM322"
    )]
    [Arguments(
        "module app;\ntrait Named {\n  name: String;\n}\nalias Bad = Named;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM324"
    )]
    [Arguments(
        "module app;\nalias Bad = ;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM001"
    )]
    [Arguments(
        "module app;\nalias Inner = List<String>;\nalias Bad = Set<Inner>;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM001"
    )]
    [Arguments(
        "module app;\nalias ShortText = String(5);\nalias Bad = Set<ShortText>;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM569"
    )]
    [Arguments(
        "module app;\nscalar Bad extending Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module other;\nalias Text = String;",
        "module app;\nscalar Bad extending app.Text;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module app;\nalias Items = List<String>;\nscalar Bad extending Items;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module platform;\nalias Broken = Missing;",
        "module app;\nscalar Bad extending platform.Broken;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM320"
    )]
    [Arguments(
        "module other;\nscalar Bad extending String @csharp(\"Domain.class\");",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: other.Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM395"
    )]
    [Arguments(
        "module app;\nscalar Bad extending String(10) @csharp(\"Domain.class\");",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bad) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM395"
    )]
    [Arguments(
        "module app;\nscalar Bad extending Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Set<Bad>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module app;\nscalar Bad extending Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Map<Bad, Int>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module app;\nscalar Bad extending Missing;",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Map<Int, Bad>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM033"
    )]
    [Arguments(
        "module app;\nscalar Bad extending String @csharp(\"Domain.class\");",
        "module app;\nentity E {\n  id: Int @primary;\n}\nquery dropped(x: Bag<Bad>) {\n  from w in Whole\n  select w\n}\nquery kept() {\n  from w in Whole\n  select w\n}",
        "ORM395"
    )]
    public async Task Every_reason_that_abandons_a_unit_always_reports_an_error_in_the_project(
        string firstFile,
        string secondFile,
        string expectedId
    )
    {
        var result = Run(
            ("schema/a.goql", firstFile),
            ("schema/b.goql", secondFile),
            ("schema/whole.goql", Whole)
        );

        var generated = string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));
        var errors = result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).ToList();

        await Assert.That(errors).IsNotEmpty();
        await Assert.That(string.Join(", ", errors.Select(x => x.Id))).Contains(expectedId);
        await Assert.That(generated).DoesNotContain("Dropped(");
        await Assert.That(generated).Contains("Kept(");
    }

    [Test]
    public async Task Abandoned_unit_over_ambiguous_alias_or_ambiguous_scalar_base_always_reports_an_error()
    {
        const string one = """
            module one;

            alias Text = String;
            entity Item {
              id: Int @primary;
            }
            """;

        const string two = """
            module two;

            alias Text = String;
            entity Item {
              id: Int @primary;
            }
            """;

        const string ambiguousAlias = """
            module app;

            alias Bad = Item;

            entity E {
              id: Int @primary;
            }

            query dropped() {
              from x in Bad
              select x
            }

            query kept() {
              from w in Whole
              select w
            }
            """;

        const string ambiguousScalar = """
            module app;

            scalar Bad extending Text;

            entity E {
              id: Int @primary;
            }

            query dropped(x: Bad) {
              from w in Whole
              select w
            }

            query kept() {
              from w in Whole
              select w
            }
            """;

        var aliasResult = Run(
            ("schema/one.goql", one),
            ("schema/two.goql", two),
            ("schema/app.goql", ambiguousAlias),
            ("schema/whole.goql", Whole)
        );

        var scalarResult = Run(
            ("schema/one.goql", one),
            ("schema/two.goql", two),
            ("schema/app.goql", ambiguousScalar),
            ("schema/whole.goql", Whole)
        );

        await Assert
            .That(
                aliasResult
                    .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                    .Select(x => x.Id)
            )
            .Contains("ORM043");

        await Assert
            .That(string.Join('\n', aliasResult.GeneratedTrees.Select(x => x.ToString())))
            .DoesNotContain("Dropped(")
            .And.Contains("Kept(");

        await Assert
            .That(
                scalarResult
                    .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                    .Select(x => x.Id)
            )
            .Contains("ORM033");

        await Assert
            .That(string.Join('\n', scalarResult.GeneratedTrees.Select(x => x.ToString())))
            .DoesNotContain("Dropped(")
            .And.Contains("Kept(");

        await Assert
            .That(
                scalarResult
                    .Diagnostics.First(x => x.Id == "ORM033")
                    .GetMessage(CultureInfo.InvariantCulture)
            )
            .Contains("Text");
    }

    private static GeneratorDriverRunResult Run(params (string Path, string Source)[] files) =>
        GeneratorTestHarness
            .CreateDriver([.. files.Select(x => new TestAdditionalText(x.Path, x.Source))])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
