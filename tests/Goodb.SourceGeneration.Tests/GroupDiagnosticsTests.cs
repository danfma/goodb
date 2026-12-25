using System.Collections.Generic;
using Goodb.Abstractions.Sessions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 022: the mistakes a `group` allows are reported by the generator, in terms of the GoodbQL.
public sealed class GroupDiagnosticsTests
{
    private const string Schema = """
        module shop;

        entity Product {
          id: Int { constraint primary; }
          name: String;
        }
        """;

    [Test]
    public async Task A_group_inside_a_group_is_refused()
    {
        var ids = Report(
            $$"""
            module shop;

            group products {
              group archived {
                {{Unit("by_id")}}
              }
            }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM051"]);
    }

    [Test]
    public async Task A_type_declared_in_a_group_is_refused()
    {
        var ids = Report(Group("products", "entity Archive { id: Int { constraint primary; } }"));

        await Assert.That(ids).Contains("ORM001");
    }

    [Test]
    [Arguments("Products")]
    [Arguments("oldProducts")]
    [Arguments("_products")]
    public async Task A_group_name_that_is_not_snake_case_is_refused(string name)
    {
        var ids = Report(Group(name, Unit("by_id")));

        await Assert.That(ids).IsEquivalentTo(["ORM052"]);
    }

    [Test]
    public async Task A_group_and_a_loose_unit_of_one_name_are_refused_across_files()
    {
        var ids = Report(Group("products", Unit("by_id")), "module shop;\n" + Unit("products"));

        await Assert.That(ids).IsEquivalentTo(["ORM053"]);
    }

    [Test]
    [Arguments("product", "ProductGroup")]
    [Arguments("products", "ShopGroups")]
    public async Task A_generated_type_named_like_an_entity_is_refused(string group, string entity)
    {
        var ids = Report(
            Group(group, Unit("by_id")),
            $$"""
            module shop;

            entity {{entity}} {
              id: Int { constraint primary; }
            }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM054"]);
    }

    [Test]
    public async Task A_group_named_like_the_class_that_declares_it_is_refused()
    {
        var ids = Report(Group("shop_groups", Unit("by_id")));

        await Assert.That(ids).IsEquivalentTo(["ORM054"]);
    }

    [Test]
    public async Task A_group_named_like_an_entity_is_allowed()
    {
        var ids = Report(Group("product", Unit("by_id")));

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("dialect")]
    [Arguments("query_async")]
    [Arguments("to_string")]
    public async Task A_group_named_like_a_member_of_the_session_is_refused(string name)
    {
        var ids = Report(Group(name, Unit("by_id")));

        await Assert.That(ids).IsEquivalentTo(["ORM055"]);
    }

    [Test]
    public async Task Every_member_of_the_session_is_a_refused_name_for_a_unit_outside_a_group()
    {
        foreach (var member in SessionMembers())
        {
            var ids = Report("module shop;\n\n" + Unit(SnakeCase(member)));

            await Assert.That(ids).IsEquivalentTo(["ORM055"]).Because(member);
        }
    }

    [Test]
    public async Task Every_member_of_the_session_is_a_refused_group_name()
    {
        foreach (var member in SessionMembers())
        {
            var ids = Report(Group(SnakeCase(member), Unit("by_id")));

            await Assert.That(ids).IsEquivalentTo(["ORM055"]).Because(member);
        }
    }

    [Test]
    [Arguments("session")]
    [Arguments("to_string")]
    [Arguments("get_type")]
    [Arguments("get_hash_code")]
    [Arguments("equals")]
    [Arguments("products_group")]
    public async Task A_reserved_unit_name_in_a_group_is_refused(string name)
    {
        var ids = Report(Group("products", Unit(name)));

        await Assert.That(ids).IsEquivalentTo(["ORM056"]);
    }

    [Test]
    public async Task Two_units_of_one_name_in_a_group_are_refused_across_files()
    {
        var ids = Report(
            Group("products", Unit("by_id")),
            Group(
                "products",
                """
                mutation by_id(@name: String) {
                  delete Product p
                  where p.name == @name
                }
                """
            )
        );

        await Assert.That(ids).IsEquivalentTo(["ORM057"]);
    }

    [Test]
    public async Task One_unit_name_in_two_groups_and_outside_them_is_allowed()
    {
        var ids = Report(
            Group("products", Unit("by_id")),
            Group("old_products", Unit("by_id")),
            "module shop;\n" + Unit("by_id")
        );

        await Assert.That(ids).IsEmpty();
    }

    // A filter that did not parse would be missing from the delete.
    [Test]
    public async Task A_syntax_error_in_a_group_emits_no_unit_of_the_file()
    {
        var result = Run(
            Schema,
            Group(
                "products",
                """
                mutation remove(@id: Int) {
                  delete Product p
                  where p.id ==
                }
                """
            )
        );

        await Assert.That(result.Diagnostics.Any(x => x.Id == "ORM001")).IsTrue();

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("Remove(")))
            .IsFalse();
    }

    // What was read of a broken file is not all it declares, so only its syntax error is reported.
    [Test]
    public async Task A_file_with_a_syntax_error_takes_no_part_in_the_name_rules()
    {
        var broken = """
            query broken(@id: Int) {
              from p in Product
              where p.id ==
            }
            """;

        var ids = Report(Group("products", Unit("session") + "\n" + broken));

        await Assert.That(ids.Distinct()).IsEquivalentTo(["ORM001"]);
    }

    private static string Unit(string name) =>
        $$"""
            query {{name}}(@id: Int) {
              from p in Product
              where p.id == @id
              select p
            }
            """;

    private static string Group(string name, string units) =>
        $"module shop;\n\ngroup {name} {{\n{units}\n}}\n";

    private static IEnumerable<string> SessionMembers() =>
        typeof(ISession)
            .GetMethods()
            .Concat(typeof(IAsyncDisposable).GetMethods())
            .Where(x => !x.IsSpecialName)
            .Select(x => x.Name)
            .Concat(typeof(ISession).GetProperties().Select(x => x.Name))
            .Concat(typeof(object).GetMethods().Where(x => !x.IsStatic).Select(x => x.Name))
            .Distinct();

    private static string SnakeCase(string name) =>
        string.Concat(
                name.Select(
                    (x, i) => char.IsUpper(x) && i > 0 ? "_" + char.ToLowerInvariant(x) : $"{x}"
                )
            )
            .ToLowerInvariant();

    private static IReadOnlyList<string> Report(params string[] files) =>
        [.. Run([Schema, .. files]).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(params string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/shop{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
