using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests;

/// <summary>A message about a rule of an entity names it as the user has to write it (085).</summary>
public sealed class RuleMessageTests
{
    [Test]
    [Arguments("check(count(amount) > 0, name: \"c\")", "'check'")]
    [Arguments("check(\"count(amount) > 0\", name: \"c\")", "'check'")]
    [Arguments("check(fold(code) != \"\", name: \"c\")", "'check'")]
    [Arguments("check(code == session.tenant && amount > 0, name: \"c\")", "'policy'")]
    [Arguments("index(code, where: count(amount) > 0, name: \"i\")", "'index'")]
    [Arguments("unique(code, where: fold(code) != \"\", name: \"u\")", "'unique'")]
    [Arguments("index(code, name: fold())", "'index'")]
    public async Task A_refusal_inside_a_rule_names_it_without_the_at(string rule, string named)
    {
        var message = string.Join("\n", MessagesOf(InRules(rule)));

        await Assert.That(message).Contains(named).And.DoesNotContain($"'@{named.Trim('\'')}'");
    }

    [Test]
    [Arguments("@check(count(amount) > 0, name: \"c\")", "'@check'")]
    public async Task A_refusal_inside_an_annotation_of_a_member_keeps_the_at(
        string annotation,
        string named
    )
    {
        var message = string.Join(
            "\n",
            MessagesOf($"module d; entity E {{ id: Int @primary; amount: Int {annotation}; }}")
        );

        await Assert.That(message).Contains(named);
    }

    [Test]
    [Arguments("entity E")]
    [Arguments("abstract entity E")]
    [Arguments("trait E")]
    [Arguments("external entity E")]
    public async Task A_refusal_of_a_rule_left_before_a_declaration_names_the_rule(
        string declaration
    )
    {
        var messages = MessagesOf(
            $"module d; @check(count(amount) > 0, name: \"c\") {declaration} {{ id: Int @primary; amount: Int; }}"
        );

        await Assert
            .That(string.Join("\n", messages))
            .Contains("'check'")
            .And.DoesNotContain("'@check'");
    }

    [Test]
    [Arguments(
        "@check(amount > 0, language: \"sql\", name: \"c\")",
        "rules { check(\"length(code) = 11\", language: \"sql\", name: \"code_length\") }"
    )]
    [Arguments(
        "@table(\"t\") @check(amount > 0, language: \"sql\", name: \"c\") @schema(\"s\")",
        "rules { check(\"length(code) = 11\", language: \"sql\", name: \"code_length\") }"
    )]
    [Arguments(
        "@index(amount, where: amount > 0, language: \"sql\", name: \"c\")",
        "rules { index(code, where: \"deleted_at IS NULL\", language: \"sql\", name: \"ix_code\") }"
    )]
    public async Task Sql_without_quotes_before_an_entity_shows_the_rules_form(
        string annotations,
        string example
    )
    {
        var messages = MessagesOf(
            $"module d; {annotations} entity E {{ id: Int @primary; amount: Int; code: String; }}"
        );

        await Assert
            .That(string.Join("\n", messages))
            .Contains($"as in {example}")
            .And.DoesNotContain("@check(\"")
            .And.DoesNotContain("@index(");
    }

    [Test]
    [Arguments(
        "alter entity A { add @check(amount > 0, language: \"sql\", name: \"c\"); }",
        "check"
    )]
    [Arguments(
        "@check(amount > 0, language: \"sql\", name: \"c\") create entity A { amount: Int; }",
        "rules { check"
    )]
    public async Task Sql_without_quotes_of_an_old_rule_in_a_migration_shows_the_rule_form(
        string text,
        string example
    )
    {
        var message = string.Join("\n", Parse(text).Diagnostics.Select(x => x.Message));

        await Assert.That(message).Contains($"as in {example}(\"length(code) = 11\"");
    }

    [Test]
    public async Task A_refusal_inside_a_rule_after_the_name_of_an_entity_names_the_rule()
    {
        var messages = MessagesOf(
            "module d; entity E @check(count(amount) > 0, name: \"c\") { id: Int @primary; amount: Int; }"
        );

        await Assert
            .That(string.Join("\n", messages))
            .Contains("not allowed in 'check'")
            .And.DoesNotContain("not allowed in '@check'");
    }

    [Test]
    [Arguments(
        "alter entity A { add @check(count(amount) > 0, name: \"c\"); }",
        "not allowed in 'check'"
    )]
    [Arguments(
        "alter entity A { add @postgres::index(amount, where: count(amount) > 0, name: \"i\"); }",
        "not allowed in 'index'"
    )]
    [Arguments(
        "alter entity A { add @check(count(amount) > 0, name: \"c\") amount: Int; }",
        "not allowed in '@check'"
    )]
    public async Task A_change_names_a_rule_or_an_annotation_by_what_it_adds(
        string text,
        string expected
    )
    {
        var message = string.Join("\n", Parse(text).Diagnostics.Select(x => x.Message));

        await Assert.That(message).Contains(expected);
    }

    [Test]
    [Arguments("check(amount > 0 1)", "expected ')' to close 'check('")]
    [Arguments("@check(amount > 0 1)", "expected ')' to close 'check('")]
    [Arguments("check", "expected '(' after 'check'")]
    [Arguments("index(amount up)", "a member of 'index'")]
    [Arguments(
        "policy(name: \"p\")",
        "Wrong arguments for 'policy': it takes a condition, as in 'policy("
    )]
    [Arguments("primary(id); primary(amount)", "'primary' is written twice")]
    public async Task Another_refusal_of_a_rule_names_it_without_the_at(
        string rule,
        string expected
    )
    {
        await Assert.That(string.Join("\n", MessagesOf(InRules(rule)))).Contains(expected);
    }

    [Test]
    [Arguments("@check(amount > 0 1)", "expected ')' to close 'check('")]
    [Arguments("@index(amount up)", "a member of 'index'")]
    public async Task A_syntax_error_of_a_rule_left_before_an_entity_names_the_rule(
        string annotation,
        string expected
    )
    {
        var messages = MessagesOf(
            $"module d; {annotation} entity E {{ id: Int @primary; amount: Int; }}"
        );

        await Assert.That(string.Join("\n", messages)).Contains(expected);
    }

    [Test]
    public async Task A_rule_before_alter_entity_is_named_without_the_at()
    {
        var message = string.Join(
            "\n",
            Parse("@check(amount > 0, language: \"sql\", name: \"c\") alter entity A;")
                .Diagnostics.Select(x => x.Message)
        );

        var afterAlter = string.Join(
            "\n",
            Parse("alter @check(count(amount) > 0, name: \"c\") entity A;")
                .Diagnostics.Select(x => x.Message)
        );

        await Assert
            .That(message)
            .Contains("as in check(\"length(code) = 11\"")
            .And.DoesNotContain("rules {");

        await Assert.That(afterAlter).Contains("not allowed in 'check'");
    }

    [Test]
    [Arguments("@primary(id) @primary(amount) entity E", "'primary' is written twice")]
    [Arguments("@policy(name: \"p\") entity E", "Wrong arguments for 'policy'")]
    [Arguments("entity E @primary(id) @primary(amount)", "'primary' is written twice")]
    [Arguments("entity E @policy(name: \"p\")", "Wrong arguments for 'policy'")]
    public async Task A_rule_left_outside_rules_is_named_once_it_is_read(
        string declaration,
        string expected
    )
    {
        var messages = MessagesOf($"module d; {declaration} {{ id: Int; amount: Int; }}");

        await Assert.That(string.Join("\n", messages)).Contains(expected);
    }

    [Test]
    [Arguments("alter entity A { add @policy(name: \"p\"); }", "Wrong arguments for 'policy'")]
    [Arguments("alter entity A { remove @policy(name: \"p\"); }", "Wrong arguments for 'policy'")]
    [Arguments(
        "alter entity A { @check(count(amount) > 0, name: \"c\") add amount: Int; }",
        "not allowed in 'check'"
    )]
    [Arguments(
        "alter entity A { @check(count(amount) > 0, name: \"c\") remove check(name: \"d\"); }",
        "not allowed in 'check'"
    )]
    [Arguments(
        "declare { @check(count(amount) > 0, name: \"c\") create entity A { amount: Int; } }",
        "not allowed in 'check'"
    )]
    [Arguments(
        "alter entity A @check(amount > 0, name: \"c\");",
        "'check' does not go after the name of 'alter entity A': a rule is changed by 'add' and 'remove'"
    )]
    [Arguments(
        "create entity A @check(amount > 0, name: \"c\") { amount: Int; }",
        "'check' goes in the 'rules' block of 'entity A'"
    )]
    [Arguments("alter entity A @max_length(3);", "'@max_length' goes after the type of a member")]
    public async Task A_migration_names_a_rule_left_outside_its_place(string text, string expected)
    {
        var message = string.Join("\n", Parse(text).Diagnostics.Select(x => x.Message));

        await Assert.That(message).Contains(expected);
    }

    [Test]
    public async Task Sql_without_quotes_after_the_name_of_an_entity_shows_the_rules_form()
    {
        var messages = MessagesOf(
            "module d; entity E @check(amount > 0, language: \"sql\", name: \"c\") { id: Int @primary; amount: Int; }"
        );

        await Assert
            .That(string.Join("\n", messages))
            .Contains("as in rules { check(\"length(code) = 11\"");
    }

    [Test]
    public async Task A_member_annotation_written_twice_keeps_the_at()
    {
        var messages = MessagesOf("module d; entity E { id: Int @primary @primary; }");

        await Assert.That(string.Join("\n", messages)).Contains("'@primary' is written twice");
    }

    [Test]
    [Arguments(
        "postgres::primary(id)",
        "'primary' concerns the model and not one database, so it takes no prefix; write 'primary'"
    )]
    [Arguments("chek(amount)", "Unknown annotation 'chek'; did you mean 'check'?")]
    [Arguments(
        "postgres::chek(amount)",
        "Unknown annotation 'postgres::chek'; the annotations are 'check', 'index', 'no_overlap', 'policy', 'primary', 'unique'"
    )]
    [Arguments("max_lenght(3)", "did you mean '@max_length' after the type of a member?")]
    [Arguments(
        "sqlite::index(amount)",
        "'sqlite::index' is refused: write 'index' for an index of every database, or 'postgres::index'"
    )]
    [Arguments("sqlite::policy(true)", "write 'postgres::policy' to run on SQLite")]
    [Arguments("primary", "'primary' over an entity says which members: write 'primary(a, b)'")]
    [Arguments("unique(code, amount, using: \"gin\")", "write them on 'postgres::index'")]
    [Arguments(
        "policy(code == session.tenant, to: \"r\")",
        "write 'postgres::policy(…, to: \"…\")'"
    )]
    [Arguments(
        "policy(code == session.tenant, force: true)",
        "write 'postgres::policy(…, force: true)'"
    )]
    public async Task A_rule_is_advised_as_a_rule(string rule, string expected)
    {
        var message = string.Join("\n", MessagesOf(InRules(rule)));

        await Assert.That(message).Contains(expected);
    }

    [Test]
    [Arguments(
        "@postgres::primary",
        "'@primary' concerns the model and not one database, so it takes no prefix; write '@primary'"
    )]
    [Arguments("@chek(amount)", "Unknown annotation '@chek'; did you mean '@check'?")]
    [Arguments("@unique(using: \"gin\")", "write them on '@postgres::index'")]
    public async Task An_annotation_of_a_member_is_advised_with_the_at(
        string annotation,
        string expected
    )
    {
        var message = string.Join(
            "\n",
            MessagesOf($"module d; entity E {{ id: Int @primary; amount: Int {annotation}; }}")
        );

        await Assert.That(message).Contains(expected);
    }

    [Test]
    [Arguments("@check(amount > 0 entity E { id: Int @primary; amount: Int; }")]
    [Arguments("@check(amount > 0\nentity E { id: Int @primary; amount: Int; }")]
    [Arguments("@check(amount > 0 abstract entity E { id: Int @primary; amount: Int; }")]
    public async Task A_rule_before_an_entity_that_is_never_closed_is_named_without_the_at(
        string declaration
    )
    {
        var message = string.Join("\n", MessagesOf($"module d; {declaration}"));

        await Assert.That(message).Contains("'check(").And.DoesNotContain("@check(");
    }

    [Test]
    public async Task A_rule_with_no_declaration_after_it_is_named_as_a_rule()
    {
        var message = string.Join(
            "\n",
            Parse("@check(amount > 0, name: \"c\") alter module m;")
                .Diagnostics.Select(x => x.Message)
        );

        await Assert
            .That(message)
            .Contains("'check' has no declaration after it")
            .And.DoesNotContain("'@check'");
    }

    [Test]
    [Arguments(
        "record R @max_length(3) { a: Int }",
        "'@max_length' goes after the type of a member"
    )]
    [Arguments(
        "record R @checked_at(commit) { a: Int }",
        "'@checked_at' goes after the type of a member"
    )]
    [Arguments("record R @unique { a: Int }", "'@unique' does not go after the name of 'record R'")]
    public async Task An_annotation_after_the_name_of_a_record_is_not_sent_to_rules(
        string record,
        string expected
    )
    {
        var message = string.Join("\n", MessagesOf($"module d; {record}"));

        await Assert.That(message).Contains(expected).And.DoesNotContain("'rules' block");
    }

    [Test]
    [Arguments("alter entity A @check(amount > 0, name: \"c\");")]
    [Arguments("alter entity A @max_length(3);")]
    [Arguments("alter entity A @checked_at(commit);")]
    public async Task What_stands_after_the_name_of_alter_entity_is_refused_once(string text)
    {
        var messages = Parse(text).Diagnostics.Select(x => x.Message).ToArray();

        await Assert.That(messages.Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("@chek(amount) entity E", "did you mean 'check'?")]
    [Arguments("@uniqe(amount) entity E", "did you mean 'unique'?")]
    public async Task A_misspelt_rule_before_an_entity_is_advised_as_a_rule(
        string declaration,
        string expected
    )
    {
        var messages = MessagesOf($"module d; {declaration} {{ id: Int @primary; amount: Int; }}");

        await Assert.That(string.Join("\n", messages)).Contains(expected);
    }

    [Test]
    public async Task A_rule_before_alter_entity_is_changed_by_add_and_remove()
    {
        var message = string.Join(
            "\n",
            Parse("alter @unique(a) entity A;").Diagnostics.Select(x => x.Message)
        );

        await Assert.That(message).Contains("are changed by 'add' and 'remove'");
    }

    private static string InRules(string rule) =>
        $"module d\nentity E {{\n  id: Int @primary\n  code: String\n  amount: Int\n  rules {{\n    {rule}\n  }}\n}}";

    private static string[] MessagesOf(string text) =>
        SchemaReader
            .Read("schema/app.goql", text, NamingConvention.SnakeCase)
            .Diagnostics.Select(x => x.Message)
            .ToArray();
}
