using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A name is looked for in its module, over all its files, and then in the whole project (049).</summary>
public sealed class ModuleReferenceTests
{
    private const string Platform = """
        module platform

        @table("operators")
        external entity Operator {
          id: Uuid @primary
          name: String
        }
        """;

    private const string Groups = """
        module academic

        entity ClassGroup {
          id: Uuid @primary
          title: String
          menus: Set<Menu>
        }
        """;

    private const string Menus = """
        module academic

        entity Menu {
          id: Uuid @primary
          class_group: ClassGroup
          operator: platform.Operator
        }
        """;

    [Test]
    public async Task A_reference_reaches_an_entity_of_another_file_and_of_another_module()
    {
        const string units = """
            module academic

            query menus() {
              from m in Menu
              order by m.class_group.title, m.operator.name
              select { m.id; group = m.class_group.title; by = m.operator.name }
            }

            query groups() { from c in ClassGroup select c { title; menus: { id; operator: { name } } } }

            query operators() { from o in platform.Operator select o }

            mutation rename(id: Uuid, name: String) {
              update platform.Operator o where o.id == id set { o.name = name }
            }
            """;

        await Assert.That(Problems(Platform, Groups, Menus, units)).IsEmpty();

        var errors = GeneratedCodeCompilation.Errors(
            [Platform, Groups, Menus, units],
            string.Empty
        );

        await Assert.That(errors.Where(IsOfNames)).IsEmpty();
    }

    [Test]
    public async Task A_name_of_two_other_modules_says_to_write_the_module()
    {
        const string one = "module one; entity Room { id: Uuid @primary }";
        const string two = "module two; entity Room { id: Uuid @primary }";
        const string uses = "module app; entity Seat { id: Uuid @primary; room: Room }";

        var problems = Problems(one, two, uses);

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);
        await Assert
            .That(problems[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("one.Room");

        await Assert
            .That(Problems(one, two, uses.Replace("room: Room", "room: two.Room")))
            .IsEmpty();
    }

    [Test]
    public async Task A_name_of_the_module_is_meant_before_that_of_another()
    {
        const string one = "module one; entity Room { id: Int @primary }";
        const string app = "module app; entity Room { id: Uuid @primary }";
        const string uses = "module app; entity Seat { id: Uuid @primary; room: Room }";

        var generated = Generated(one, app, uses);

        await Assert.That(generated).Contains("public required RoomKey Room");

        await Assert
            .That(generated)
            .DoesNotContain("public required global::Schema.One.RoomKey Room");

        await Assert.That(generated).Contains("new(\"room_id\", \"Uuid\", true, false)");
    }

    [Test]
    public async Task Two_modules_may_refer_to_each_other()
    {
        const string one = "module one; entity A { id: Uuid @primary; b: two.B? }";
        const string two = "module two; entity B { id: Int @primary; a: one.A? }";

        await Assert.That(Problems(one, two)).IsEmpty();

        var generated = Generated(one, two);

        await Assert.That(generated).Contains("REFERENCES \"two\".\"b\"");
        await Assert.That(generated).Contains("REFERENCES \"one\".\"a\"");
    }

    [Test]
    public async Task Extending_a_scalar_a_trait_and_an_alias_reach_other_files_and_modules()
    {
        const string shared = """
            module shared

            scalar Code extending String @max_length(3)
            alias Money = Decimal
            trait Stamped { created_at: DateTime }
            abstract entity Named { name: String }
            """;

        const string app = """
            module app

            entity Product extending Named, shared.Stamped {
              id: Uuid @primary
              code: Code
              other: shared.Code
              price: Money
              cost: shared.Money
              codes: Set<shared.Code>
            }
            """;

        var problems = Problems(shared, app);

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM331"]);

        var generated = Generated(shared, app.Replace("codes: Set<shared.Code>", ""));

        await Assert.That(generated).Contains("public required string Code");
        await Assert.That(generated).Contains("public required decimal Cost");
        await Assert.That(generated).Contains("public required string Name");
        await Assert.That(generated).Contains("public required global::System.DateTime CreatedAt");
    }

    [Test]
    public async Task A_cycle_of_extending_over_files_is_refused()
    {
        const string one = "module app; abstract entity A extending B { a: Int }";
        const string two = "module app; abstract entity B extending A { b: Int }";

        await Assert.That(Problems(one, two).Select(x => x.Id)).Contains("ORM435");
    }

    [Test]
    public async Task An_external_entity_is_mapped_and_never_created()
    {
        var generated = Generated(Platform, Groups, Menus);
        var binding = Source(Platform, "Operator.Binding");

        await Assert.That(binding).DoesNotContain("CREATE TABLE");
        await Assert.That(binding).DoesNotContain("CREATE SCHEMA");
        await Assert.That(binding).Contains("\"platform\".\"operators\"");
        await Assert.That(generated).Contains("REFERENCES \"platform\".\"operators\"");
    }

    [Test]
    [Arguments("module app; external abstract entity A { id: Uuid @primary; }", "ORM430")]
    [Arguments("module app; external trait A { id: Uuid @primary; }", "ORM430")]
    [Arguments("module app; external scalar A extending String;", "ORM430")]
    [Arguments(
        "module app; external entity A { id: Uuid @primary } entity B extending A { x: Int }",
        "ORM431"
    )]
    [Arguments(
        "module app; external entity A { id: Uuid @primary } entity A { id: Uuid @primary }",
        "ORM432"
    )]
    public async Task External_is_held_to_its_rules(string schema, string id) =>
        await Assert.That(Problems(schema).Select(x => x.Id)).Contains(id);

    [Test]
    public async Task An_alias_with_the_name_of_a_module_that_the_unit_qualifies_by_is_refused()
    {
        const string units = """
            module academic

            query q() {
              from platform in Menu
              where any(from o in platform.Operator where o.id == platform.operator_id)
              select platform
            }
            """;

        await Assert
            .That(Problems(Platform, Groups, Menus, units).Select(x => x.Id))
            .Contains("ORM434");
    }

    [Test]
    [Arguments("module m; alias a = m.b; alias b = Int; entity E { id: Uuid @primary; x: a }")]
    [Arguments("module m; alias a = m.b; alias b = Int; entity E { id: Uuid @primary; x: b }")]
    public async Task An_alias_names_a_later_one_by_its_module(string schema) =>
        await Assert.That(Problems(schema)).IsEmpty();

    [Test]
    public async Task An_alias_that_names_itself_by_its_module_is_a_cycle()
    {
        var problems = Problems("module m; alias a = m.a");

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM321"]);
    }

    [Test]
    public async Task A_cycle_of_aliases_over_modules_is_refused()
    {
        var problems = Problems(
            "module one; alias a = two.b; entity E { id: Uuid @primary; x: a }",
            "module two; alias b = one.a"
        );

        await Assert.That(problems.Select(x => x.Id)).Contains("ORM321");
    }

    [Test]
    public async Task A_chain_of_aliases_may_go_to_and_fro_between_modules()
    {
        string[] files =
        [
            "module one; alias a1 = two.b1; alias a2 = two.b2; alias a3 = two.b3; entity E { id: Uuid @primary; x: a1 }",
            "module two; alias b1 = one.a2; alias b2 = one.a3; alias b3 = Int",
        ];

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("int X");
    }

    [Test]
    public async Task A_scalar_of_two_other_modules_says_to_write_the_module()
    {
        var problems = Problems(
            "module one; scalar Code extending String",
            "module two; scalar Code extending String @max_length(3)",
            "module app; entity Seat { id: Uuid @primary; code: Code }"
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);
        await Assert
            .That(problems[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("one.Code");
    }

    [Test]
    public async Task Files_of_one_module_that_differ_are_not_told_to_write_the_module()
    {
        var problems = Problems(
            "module platform; abstract entity Base { a: Int }",
            "module platform; abstract entity Base { b: Int }",
            "module app; entity E extending platform.Base { id: Uuid @primary }"
        );

        var told = problems.Single(x => x.Id == "ORM043").GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(told).DoesNotContain("platform.platform");
        await Assert.That(told).Contains("differently");
    }

    [Test]
    public async Task A_concrete_entity_that_files_declare_differently_is_told_once()
    {
        var problems = Problems(
            "module platform; entity Room { id: Uuid @primary; a: Int }",
            "module platform; entity Room { id: Uuid @primary; b: Int }",
            "module app; entity Seat { id: Uuid @primary; room: Room }"
        );

        await Assert.That(problems.Select(x => x.Id)).DoesNotContain("ORM043");
    }

    [Test]
    public async Task A_map_key_of_two_other_modules_says_to_write_the_module()
    {
        var problems = Problems(
            "module one; scalar Code extending String",
            "module two; scalar Code extending String @max_length(3)",
            "module app; entity Item { id: Uuid @primary; seat: Seat } "
                + "entity Seat { id: Uuid @primary; items: Map<Code, Item> }"
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);
    }

    [Test]
    public async Task A_key_of_a_map_of_values_of_two_other_modules_says_to_write_the_module()
    {
        var problems = Problems(
            "module one; scalar Code extending String",
            "module two; scalar Code extending String @max_length(3)",
            "module app; entity Seat { id: Uuid @primary; counts: Map<Code, Int> }"
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);
    }

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Problems(
        params string[] files
    ) => Run(files).Diagnostics;

    private static string Generated(params string[] files) =>
        string.Join("\n", Run(files).GeneratedTrees.Select(x => x.ToString()));

    private static string Source(string file, string type) =>
        Run(file)
            .Results[0]
            .GeneratedSources.Single(x => x.HintName.Contains(type))
            .SourceText.ToString();

    private static GeneratorDriverRunResult Run(params string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    // The entity and its binding compile only in a project that references Goodb.
    private static bool IsOfNames(Diagnostic error) => error.Id is "CS0246" or "CS0234" or "CS0103";
}
