using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 066: <c>@default(f())</c> calls a declared function of the database.</summary>
public sealed class DefaultCallTests
{
    private const string Functions = """
        module app;

        session tenant: Uuid;

        function new_id(): Uuid = postgres::"pg_catalog.gen_random_uuid", sqlite::"new_id";
        function next_code(prefix: String, width: Int): String = "public.next_code";
        function maybe(): String? = "maybe";
        function server_only(): String = postgres::"server_only";
        """;

    private const string Product = """
        entity Product {
          id: Uuid @primary @default(new_id());
          code: String @default(next_code("P", 6));
          name: String;
        }
        """;

    [Test]
    public async Task The_column_has_the_call_as_its_default_in_each_database()
    {
        var generated = Generated(Product);

        await Assert.That(generated).Contains("DEFAULT \"pg_catalog\".\"gen_random_uuid\"()");
        await Assert.That(generated).Contains("DEFAULT (\"new_id\"())");
        await Assert.That(generated).Contains("DEFAULT \"public\".\"next_code\"(");
    }

    [Test]
    public async Task An_insert_that_leaves_the_member_out_calls_the_function_and_returns_the_key()
    {
        var generated = Generated(
            Product,
            "mutation add(name: String) { insert Product p { p.name = name } returning p }"
        );

        await Assert.That(generated).Contains("\"pg_catalog\".\"gen_random_uuid\"()");
        await Assert.That(generated).Contains("RETURNING \"id\"");
        await Assert.That(generated).Contains("Product> Add(");
    }

    [Test]
    public async Task A_member_that_a_command_assigns_is_not_called_for()
    {
        var generated = Generated(
            "entity Item { id: Int @primary; token: Uuid @default(new_id()); }",
            "mutation add(id: Int, token: Uuid) { insert Item i { i.id = id i.token = token } }"
        );

        var inserts = generated.Split('\n').Where(x => x.Contains("INSERT INTO")).ToList();

        await Assert.That(inserts).IsNotEmpty();
        await Assert.That(inserts.Any(x => x.Contains("gen_random_uuid"))).IsFalse();
    }

    [Test]
    [Arguments("a: String @default(nothing());", "ORM156")]
    [Arguments("a: Int @default(new_id());", "ORM156")]
    [Arguments("a: String @default(next_code(\"P\"));", "ORM156")]
    [Arguments("a: String @default(next_code(1, 6));", "ORM156")]
    [Arguments("a: String @default(maybe());", "ORM156")]
    [Arguments("a: String @default(other::maybe());", "ORM156")]
    [Arguments("a: String @default(other.maybe());", "ORM156")]
    [Arguments("a: String? @default(app::maybe());", "ORM156")]
    [Arguments("a: String @default(next_code(a, 6));", "ORM525")]
    [Arguments("a: String @default(next_code(session::tenant, 6));", "ORM525")]
    [Arguments("a: String @default(next_code(maybe(), 6));", "ORM525")]
    public async Task What_no_default_may_call_is_refused(string member, string expected)
    {
        var reported = Filled.Diagnostics(
            $"{Functions}\nentity T {{ id: Int @primary; {member} }}"
        );

        await Assert.That(reported.Select(x => x[..6]).Distinct()).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task A_member_that_can_be_null_takes_a_result_that_can()
    {
        var reported = Filled.Diagnostics(
            $"{Functions}\nentity T {{ id: Int @primary; a: String? @default(maybe()); }}"
        );

        await Assert.That(reported).IsEmpty();
    }

    [Test]
    public async Task A_default_may_name_its_own_module()
    {
        var reported = Filled.Diagnostics(
            $"{Functions}\nentity T {{ id: Int @primary; a: String? @default(app.maybe()); }}"
        );

        await Assert.That(reported).IsEmpty();
    }

    [Test]
    public async Task A_part_of_a_key_of_several_takes_no_function()
    {
        var reported = Filled.Diagnostics(
            $$"""
            {{Functions}}
            entity T { a: Uuid @default(new_id()); b: Int; rules { primary(a, b); } }
            """
        );

        await Assert.That(reported.Select(x => x[..6]).Distinct()).IsEquivalentTo(["ORM156"]);
    }

    [Test]
    public async Task A_conflict_over_a_key_that_a_function_fills_meets_no_row()
    {
        var reported = Filled.Diagnostics(
            $"{Functions}\n{Product}",
            "mutation add(name: String) { insert Product p matched by p.id { p.name = name } else discard }"
        );

        await Assert.That(reported.Select(x => x[..6]).Distinct()).IsEquivalentTo(["ORM526"]);
    }

    [Test]
    public async Task A_conflict_over_an_assigned_key_can_meet_a_row()
    {
        var reported = Filled.Diagnostics(
            $"{Functions}\n{Product}",
            "mutation add(id: Uuid, name: String) { insert Product p matched by p.id { p.id = id p.name = name } else discard }"
        );

        await Assert.That(reported).IsEmpty();
    }

    [Test]
    public async Task What_is_generated_compiles()
    {
        var errors = Filled.CompileErrors(
            $"{Functions}\n{Product}\nentity Note {{ id: Uuid @primary @default(new_id()); on: Product; text: String @default(server_only()); }}",
            """
            mutation add(name: String) {
              with product = (insert Product p { p.name = name })
              insert Note n { n.on = product }
            }
            """
        );

        await Assert.That(errors).IsEmpty();
    }

    private static string Generated(string entities, string units = "") =>
        Filled.Generated($"{Functions}\n{entities}", units);
}
