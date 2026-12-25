using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 028: `@name(arguments)` in front of what it describes.
public sealed class AnnotationTests
{
    private const string Id = "@primary id: Int;";

    private const string Example = """
        @schema("sales")
        module sales;

        @min(0)
        scalar Money extending Decimal;

        @table("tb_clientes", schema: "public")
        entity Customer {
          @primary @column("cod_cliente")
          id: Long;

          @column("razao_social") @max_length(120)
          name: String;

          @unique(name: "clientes_email_key")
          email: String?;
        }

        @table("tb_notas", schema: "fiscal")
        @unique(customer, number)
        @check(issued_at <= due_at, name: "notas_datas")
        entity Invoice {
          @primary id: Long;
          number: Int;
          issued_at: Date;
          due_at: Date;
          @column("cliente_ref") customer: Customer;
          total: Money;
        }

        @primary(invoice, position)
        entity InvoiceLine { invoice: Invoice; position: Int; description: String; }
        """;

    [Test]
    public async Task The_example_builds()
    {
        var result = Run(Example);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("Customer", "\"tb_clientes\"")]
    [Arguments("Customer", "\"cod_cliente\"")]
    [Arguments("Customer", "clientes_email_key")]
    [Arguments("Customer", "length(\"razao_social\") <= 120")]
    [Arguments("Invoice", "\"fiscal\".\"tb_notas\"")]
    [Arguments("Invoice", "UNIQUE (\"cliente_ref\", \"number\")")]
    [Arguments("Invoice", "notas_datas")]
    [Arguments("Invoice", "\"total\" >= 0")]
    [Arguments("InvoiceLine", "PRIMARY KEY (\"invoice_id\", \"position\")")]
    public async Task The_example_says_this(string entity, string sql)
    {
        var binding = Run(Example)
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith($".{entity}.Binding.g.cs", System.StringComparison.Ordinal)
            )
            .SourceText.ToString();

        await Assert.That(binding).Contains(sql);
    }

    [Test]
    [Arguments("@uniqe a: Int;", "@unique")]
    [Arguments("@maxlength(3) a: String;", "@max_length")]
    [Arguments("@colum(\"x\") a: Int;", "@column")]
    public async Task An_unknown_annotation_names_the_closest(string member, string closest) =>
        await Refused(Entity(member), "ORM106", closest);

    [Test]
    [Arguments("@unique(a, b) a: Int; b: Int;", "'@unique(a, b)' before 'entity E'")]
    [Arguments("@primary(a) a: Int;", "before 'entity E'")]
    [Arguments("@table(\"t\") a: Int;", "@table")]
    [Arguments("@schema(\"s\") a: Int;", "@schema")]
    [Arguments("@column(\"x\") a: Set<E>;", "collection")]
    [Arguments("@unique a: E;", "reference")]
    public async Task A_member_refuses_what_is_not_about_it(string member, string message) =>
        await Refused(Entity(member), "ORM036", message);

    [Test]
    [Arguments("@unique", "@unique(")]
    [Arguments("@primary", "@primary(")]
    [Arguments("@column(\"x\")", "@column")]
    [Arguments("@schema(\"s\")", "@schema")]
    [Arguments("@min(0)", "member")]
    [Arguments("@concurrency", "member")]
    public async Task An_entity_refuses_what_is_not_about_it(string annotation, string message) =>
        await Refused($"{annotation} entity E {{ {Id} }}", "ORM036", message);

    [Test]
    public async Task A_table_of_an_abstract_entity_means_nothing() =>
        await Refused(
            $"@table(\"t\") abstract entity A {{ x: Int; }} entity E extending A {{ {Id} }}",
            "ORM036",
            "abstract"
        );

    [Test]
    [Arguments("@table(\"t\") scalar S extending Int;")]
    [Arguments("@column(\"t\") scalar S extending Int;")]
    public async Task A_scalar_takes_constraints_alone(string scalar) =>
        await Refused(scalar, "ORM036", "scalar");

    [Test]
    [Arguments("@unique query all_of() { from e in E select e }", "query")]
    [Arguments("@unique mutation drop_all(id: Int) { delete E e where e.id == id }", "mutation")]
    [Arguments("@unique group things { query all_of() { from e in E select e } }", "group")]
    [Arguments("group things { @unique query all_of() { from e in E select e } }", "query")]
    public async Task A_unit_takes_no_annotation_yet(string unit, string kind) =>
        await Refused($"entity E {{ {Id} }} {unit}", "ORM036", $"a {kind} yet");

    [Test]
    [Arguments("@column(\"x\") @column(\"y\") a: Int;")]
    [Arguments("@unique @unique(name: \"u\") a: Int;")]
    [Arguments("@min(0) @min(1) a: Int;")]
    public async Task An_annotation_that_is_there_once_is_not_repeated(string member) =>
        await Refused(Entity(member), "ORM107", "");

    [Test]
    [Arguments("@primary(a) @primary(b)")]
    [Arguments("@table(\"x\") @table(\"y\")")]
    public async Task An_entity_has_one_key_and_one_table(string annotations) =>
        await Refused($"{annotations} entity E {{ a: Int; b: Int; }}", "ORM107", "");

    [Test]
    [Arguments("@check(a > 0) @check(a < 9, name: \"low\") entity E { @primary a: Int; }")]
    [Arguments("@unique(a) @unique(b) entity E { @primary a: Int; b: Int; }")]
    [Arguments("entity E { @primary id: Int; @check(a > 0) @check(a < 9, name: \"low\") a: Int; }")]
    public async Task Check_and_unique_of_an_entity_may_repeat(string entity)
    {
        var result = Run("module app;\n" + entity);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("entity E { @primary id: Int; @unique }")]
    [Arguments("entity E { @primary id: Int; } @unique(id)")]
    [Arguments("@min(0)")]
    public async Task An_annotation_needs_something_after_it(string declarations) =>
        await Refused(declarations, "ORM108", "");

    [Test]
    [Arguments("@unique(nam: \"x\") a: Int;")]
    [Arguments("@unique(name: \"x\", name: \"y\") a: Int;")]
    [Arguments("@unique(name: x) a: Int;")]
    [Arguments("@max(schema: \"x\") a: Int;")]
    [Arguments("@range(name: \"r\", 1, 2) a: Int;")]
    [Arguments("@primary(name: \"k\", 1) a: Int;")]
    [Arguments("@column(1) a: Int;")]
    [Arguments("@column a: Int;")]
    public async Task Wrong_arguments_are_refused(string member) =>
        await Refused(Entity(member), "ORM109", "");

    [Test]
    [Arguments("@max(1, 2) a: Int;")]
    [Arguments("@max a: Int;")]
    [Arguments("@range(1) a: Int;")]
    [Arguments("@one_of a: Int;")]
    [Arguments("@check() a: Int;")]
    public async Task Wrong_number_of_values_of_a_constraint_is_refused(string member) =>
        await Refused(Entity(member), "ORM118", "");

    [Test]
    [Arguments("@unique(\"a\")")]
    [Arguments("@table")]
    [Arguments("@table(\"\")")]
    [Arguments("@table(\"t\", \"s\")")]
    public async Task Wrong_arguments_of_an_entity_are_refused(string annotation) =>
        await Refused($"{annotation} entity E {{ @primary a: Int; }}", "ORM109", "");

    [Test]
    [Arguments("@unique(a, ghost)", "ghost")]
    [Arguments("@primary(ghost, a)", "ghost")]
    [Arguments("@unique(ownr, a)", "ownr")]
    [Arguments("@check(ghost > 0)", "ghost")]
    public async Task Every_member_named_is_checked(string annotation, string member) =>
        await Refused(
            $"entity O {{ {Id} }} {annotation} entity E {{ a: Int; owner: O; }}",
            "ORM031",
            member
        );

    [Test]
    [Arguments("@primary(owner, a)", "owner: O?;")]
    [Arguments("@primary(owner)", "owner: O;")]
    public async Task A_key_takes_no_optional_reference_and_not_one_alone(
        string annotation,
        string reference
    ) =>
        await Refused(
            $"entity O {{ {Id} }} {annotation} entity E {{ a: Int; {reference} }}",
            "ORM036",
            "key"
        );

    [Test]
    public async Task Annotations_of_an_abstract_entity_and_a_scalar_are_inherited()
    {
        var result = Run(
            """
            module app;
            @max_length(3) scalar Code extending String;
            @unique(code, n)
            abstract entity Coded { @column("cd") code: Code; n: Int; }
            entity E extending Coded { @primary id: Int; }
            """
        );

        var binding = result
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith(".E.Binding.g.cs", System.StringComparison.Ordinal)
            )
            .SourceText.ToString();

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(binding).Contains("length(\"cd\") <= 3");
        await Assert.That(binding).Contains("UNIQUE (\"cd\", \"n\")");
    }

    [Test]
    [Arguments("id: Int { constraint primary; }", "'@primary id: Int;'")]
    [Arguments(
        "id: Int { constraint primary; annotation column(\"k\"); }",
        "'@primary @column(\"k\") id: Int;'"
    )]
    [Arguments(
        "@primary id: Int; n: String? { constraint max_length(value = 5) as n_len; }",
        "'@max_length(5, name: \"n_len\") n: String?;'"
    )]
    [Arguments(
        "@primary id: Int; n: Int { constraint range(max = 9, min = 1); }",
        "'@range(1, 9) n: Int;'"
    )]
    [Arguments(
        "@primary id: Int; n: Int { constraint check (n > 0 && n < 9); }",
        "'@check(n > 0 && n < 9) n: Int;'"
    )]
    [Arguments("id: Int primary;", "'@primary id: Int;'")]
    [Arguments("id: Int db(\"k\");", "'@column(\"k\") id: Int;'")]
    [Arguments("@primary id: Int; n: Set<E> {}", "'n: Set<E>;'")]
    public async Task An_old_member_shows_the_new_text(string members, string newText) =>
        await Refused($"entity E {{ {members} }}", "ORM105", newText);

    [Test]
    [Arguments("constraint unique on (a, b);", "'@unique(a, b)' before 'entity E'")]
    [Arguments(
        "constraint primary on (a, b) as k;",
        "'@primary(a, b, name: \"k\")' before 'entity E'"
    )]
    [Arguments("constraint check (a < b) as o;", "'@check(a < b, name: \"o\")' before 'entity E'")]
    [Arguments("constraint min(0) on (a);", "'@min(0)' before the member")]
    public async Task An_old_constraint_of_an_entity_shows_the_new_text(
        string statement,
        string newText
    ) => await Refused($"entity E {{ a: Int; b: Int; {statement} }}", "ORM105", newText);

    [Test]
    [Arguments("entity E db(\"t\") { @primary id: Int; }", "'@table(\"t\")' before 'entity E'")]
    [Arguments(
        "entity E db(\"s\", \"t\") { @primary id: Int; }",
        "'@table(\"t\", schema: \"s\")' before 'entity E'"
    )]
    [Arguments(
        "scalar S extending Int { constraint min(0); }",
        "'@min(0) scalar S extending Int;'"
    )]
    [Arguments("scalar S extending Int { }", "'scalar S extending Int;'")]
    public async Task An_old_declaration_shows_the_new_text(string declaration, string newText) =>
        await Refused(declaration, "ORM105", newText);

    // Neither takes what stood in the old form, so the text to write leaves it out: it would be refused.
    [Test]
    [Arguments("abstract entity E db(\"t\") { id: Int; }", "'abstract entity E'")]
    [Arguments("abstract entity E db(\"s\", \"t\") { id: Int; }", "'abstract entity E'")]
    [Arguments(
        "scalar S extending Int { constraint min(0); annotation column(\"c\"); }",
        "'@min(0) scalar S extending Int;', without '@column(\"c\")', which a scalar does not take"
    )]
    [Arguments(
        "scalar S extending Int { constraint unique on (a, b); }",
        "'scalar S extending Int;', without '@unique(a, b)', which a scalar does not take"
    )]
    public async Task An_old_declaration_suggests_only_what_it_takes(
        string declaration,
        string newText
    )
    {
        var diagnostics = Run($"module app;\n{declaration}").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105"]);
        await Assert.That(Message(diagnostics[0])).Contains(newText);
    }

    // What it names is still checked, as for one written among the statements of the entity.
    [Test]
    public async Task A_key_of_several_members_in_the_block_of_one_is_of_the_entity()
    {
        var diagnostics = Run(
            "module app;\nentity E { a: Int { constraint unique on (a, nope); } b: Int; }"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105", "ORM031"]);
    }

    [Test]
    public async Task A_key_written_in_the_block_of_a_reference_is_checked_too()
    {
        var diagnostics = Run(
            "module app;\nentity O { @primary id: Int; }\n"
                + "entity E { @primary id: Int; o: O { constraint unique on (o, nope); } }"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105", "ORM031"]);
    }

    [Test]
    public async Task An_old_module_shows_the_new_text()
    {
        var diagnostics = Run("module app db(\"s\");\nentity E { @primary id: Int; }").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105"]);
        await Assert.That(Message(diagnostics[0])).Contains("'@schema(\"s\") module app;'");
    }

    [Test]
    public async Task A_file_of_old_forms_says_nothing_else()
    {
        var diagnostics = Run(
            """
            module app db("s");

            scalar Code extending String {
              constraint max_length(3);
            }

            entity Owner db("owners") {
              id: Int { constraint primary; }
              code: Code { constraint unique as owner_code; annotation column("cd"); }
              constraint check (code != "");
            }

            entity Pet { id: Int primary; owner: Owner { annotation column("o"); } constraint unique on (owner, id); }

            query pets() { from p in Pet order by p.id select p }

            mutation add_pet(id: Int, owner: Int) { insert Pet p { p.id = id p.owner = owner } }
            """
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM105"]);
        await Assert.That(diagnostics.Length).IsEqualTo(9);
    }

    // Where there is no module, what stands before the first unit is still read once.
    [Test]
    public async Task The_first_unit_of_a_file_without_a_module_takes_no_annotation()
    {
        var diagnostics = Run(
            "@column(\"x\") query all_of() { from e in E select e }\nentity E { @primary id: Int; }"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM095", "ORM036"]);
    }

    [Test]
    public async Task A_check_of_a_name_alone_has_no_expression() =>
        await Refused(Entity("@check(name: \"x\") a: String;"), "ORM118", "expression");

    [Test]
    public async Task One_reference_named_twice_is_not_a_key_of_two() =>
        await Refused(
            $"entity O {{ {Id} }} @primary(owner, owner) entity E {{ a: Int; owner: O; }}",
            "ORM036",
            "more than once"
        );

    // What the message says to write means what the converter writes.
    [Test]
    [Arguments("constraint range(max = 9, min = 1);", "'@range(1, 9) n: Int;'")]
    [Arguments("constraint range(max = 10);", "'@range(10) n: Int;'")]
    [Arguments("constraint max;", "'@max n: Int;'")]
    public async Task An_old_bound_shows_the_values_that_were_written(
        string statement,
        string newText
    ) => await Refused(Entity($"n: Int {{ {statement} }}"), "ORM105", newText);

    [Test]
    public async Task An_old_block_with_a_constraint_of_the_entity_shows_all_of_it() =>
        await Refused(
            Entity("b: Int; n: String { constraint max_length(5); constraint unique on (n, b); }"),
            "ORM105",
            "'@max_length(5) n: String;' and '@unique(n, b)' before 'entity E'"
        );

    // The text shown must build: a reference takes no constraint.
    [Test]
    public async Task An_old_constraint_of_a_reference_is_to_be_removed() =>
        await Refused(
            $"entity O {{ {Id} }} entity E {{ {Id} owner: O {{ constraint unique; annotation column(\"o\"); }} }}",
            "ORM105",
            "'@column(\"o\") owner: O;', without '@unique', which a reference does not take"
        );

    [Test]
    [Arguments("constraint unique;")]
    [Arguments("constraint primary;")]
    public async Task An_old_key_of_an_entity_that_named_no_member_had_no_effect(
        string statement
    ) => await Refused(Entity(statement), "ORM105", "nothing");

    [Test]
    public async Task An_empty_column_name_is_refused() =>
        await Refused(Entity("@column(\"\") a: Int;"), "ORM109", "empty");

    [Test]
    [Arguments("id: Int { constraint primary; annotation column(\"\"); }", "'@primary id: Int;'")]
    [Arguments("id: Int db(\"\");", "'id: Int;'")]
    public async Task An_old_empty_column_name_had_no_effect(string member, string newText) =>
        await Refused($"entity E {{ {member} }}", "ORM105", newText);

    // The expression ends where it can go on no further, and only ',' and 'name:' may follow it.
    [Test]
    [Arguments("@check(a <= name name: \"n\")")]
    [Arguments("@check(a > 0 name: \"n\")")]
    [Arguments("@check(a :: int > 0)")]
    public async Task A_check_takes_nothing_after_its_expression_but_its_name(string annotation) =>
        await Refused(
            $"{annotation} entity E {{ @primary a: Int; name: Int; }}",
            "ORM001",
            "@check("
        );

    [Test]
    [Arguments("@min(1 + 2)")]
    [Arguments("@min(-(1))")]
    [Arguments("@range(1 2)")]
    [Arguments("@unique(name: \"a\" \"b\")")]
    public async Task What_follows_a_badly_written_annotation_is_still_read(string annotation)
    {
        var diagnostics = Run(
            $"module app;\nentity E {{ {Id} {annotation} x: Int; y: Gone; }}"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM001", "ORM002"]);
    }

    [Test]
    [Arguments("@unique(a, b,) entity E { @primary a: Int; b: Int; }")]
    [Arguments("@check(a > 0,) entity E { @primary a: Int; }")]
    [Arguments("entity E { @primary id: Int; @one_of(1, 2,) a: Int; }")]
    public async Task No_comma_ends_the_arguments(string declarations) =>
        await Refused(declarations, "ORM109", "','");

    [Test]
    public async Task Empty_parentheses_may_stay()
    {
        var result = Run("module app;\nentity E { @primary() id: Int; @unique() a: Int; }");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("entity E { @primary id: Int; @primary @unique }")]
    [Arguments("@primary @unique")]
    [Arguments("entity E { @primary id: Int; } @primary @unique abstract foo")]
    [Arguments("entity E { @primary id: Int; } @primary @unique command c() { }")]
    [Arguments("entity E { @primary id: Int; } group g { @primary @unique command c() { } }")]
    public async Task Every_annotation_that_stands_before_nothing_is_said(string declarations)
    {
        var diagnostics = Run("module app;\n" + declarations).Diagnostics;

        var dangling = diagnostics.Where(x => x.Id == "ORM108").Select(Message).ToList();

        await Assert.That(dangling.Count).IsEqualTo(2);
        await Assert.That(dangling.Any(x => x.Contains("@primary"))).IsTrue();
        await Assert.That(dangling.Any(x => x.Contains("@unique"))).IsTrue();
    }

    [Test]
    [Arguments("id: Int db(\"id\") garbage;")]
    [Arguments("id: Int primary garbage;")]
    public async Task What_follows_a_removed_modifier_is_not_swallowed(string member)
    {
        var diagnostics = Run($"module app;\nentity E {{ {member} }}").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105", "ORM001"]);
    }

    private static string Entity(string member) => $"entity E {{ {Id} {member} }}";

    private static async Task Refused(string declarations, string id, string message)
    {
        var diagnostics = Run("module app;\n" + declarations).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(new[] { id });
        await Assert.That(Message(diagnostics[0])).Contains(message);
    }

    private static string Message(Diagnostic diagnostic) =>
        diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private static GeneratorDriverRunResult Run(string text) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("app.goql", text))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
