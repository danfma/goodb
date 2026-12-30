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
    [Arguments("check(code == session::tenant && amount > 0, name: \"c\")", "'policy'")]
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
    [Arguments("alter entity A { add @check(amount > 0, language: \"sql\", name: \"c\"); }")]
    [Arguments(
        "@check(amount > 0, language: \"sql\", name: \"c\") create entity A { amount: Int; }"
    )]
    public async Task Sql_without_quotes_of_an_old_rule_in_a_migration_shows_the_rule_form(
        string text
    )
    {
        var message = string.Join("\n", Parse(text).Diagnostics.Select(x => x.Message));

        await Assert
            .That(message)
            .Contains("check(\"length(code) = 11\"")
            .And.DoesNotContain("@check(\"");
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

    private static string InRules(string rule) =>
        $"module d\nentity E {{\n  id: Int @primary\n  code: String\n  amount: Int\n  rules {{\n    {rule}\n  }}\n}}";

    private static string[] MessagesOf(string text) =>
        SchemaReader
            .Read("schema/app.goql", text, NamingConvention.SnakeCase)
            .Diagnostics.Select(x => x.Message)
            .ToArray();
}
