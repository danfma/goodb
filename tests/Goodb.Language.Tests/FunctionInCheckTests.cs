using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Language.Tests.Replay;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary>Feature 124: a check calls the functions of a text that the language has, and no other.</summary>
public sealed class FunctionInCheckTests
{
    private const string Blanks = "E'\\t\\n\\u000b\\f\\r \\u0085\\u00a0\\u1680\\u2000";

    [Test]
    [Arguments("lower(s) == s", "lower(\"s\") = \"s\"", "lower(\"s\") = \"s\"")]
    [Arguments("upper(s) == s", "upper(\"s\") = \"s\"", "upper(\"s\") = \"s\"")]
    [Arguments("length(s) == 3", "length(\"s\") = 3", "length(\"s\") = 3")]
    [Arguments("std.length(s) == 3", "length(\"s\") = 3", "length(\"s\") = 3")]
    [Arguments("contains(s, \"%\")", "(strpos(\"s\", '%') > 0)", "(instr(\"s\", '%') > 0)")]
    [Arguments("starts_with(s, \"a_\")", "starts_with(\"s\", 'a_')", "(instr(\"s\", 'a_') = 1)")]
    [Arguments(
        "ends_with(s, o)",
        "starts_with(reverse(\"s\"), reverse(\"o\"))",
        "(substr(\"s\", length(\"s\") - length(\"o\") + 1) = \"o\")"
    )]
    [Arguments("length(k) == 2", "length(\"k\"::text) = 2", "length(\"k\") = 2")]
    public async Task A_check_has_the_SQL_of_the_call(
        string condition,
        string postgres,
        string sqlite
    )
    {
        var constraint = LoweredSchemas
            .TableOf(
                $"module app; entity E {{ id: Int @primary; s: String; o: String?; k: String @postgres::column_type(\"varchar(9)\"); rules {{ check(id > 0 || {condition}) }} }}"
            )
            .TableConstraints!.Single();

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .IsEqualTo($"\"id\" > 0 OR {postgres}");

        await Assert
            .That(SqliteRenderer.Instance.CheckCondition(constraint))
            .IsEqualTo($"\"id\" > 0 OR {sqlite}");
    }

    // With the durations of 126 in one condition.
    [Test]
    public async Task A_check_calls_a_function_of_a_text_and_moves_an_instant()
    {
        var constraint = LoweredSchemas
            .TableOf(
                "module app; entity E { id: Int @primary; code: String; starts: DateTime; until: DateTime; rules { check(length(trim(code)) > 0 && until > starts + minutes(5)) } }"
            )
            .TableConstraints!.Single();

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .StartsWith("length(btrim(\"code\", ")
            .And.EndsWith(
                "\"until\" > (((\"starts\") AT TIME ZONE 'UTC' + make_interval(mins => 5)) AT TIME ZONE 'UTC')"
            );

        await Assert
            .That(SqliteRenderer.Instance.CheckCondition(constraint))
            .StartsWith("length(trim(\"code\", ")
            .And.Contains("goodb_add_seconds(\"starts\", ");
    }

    [Test]
    public async Task What_trim_takes_away_is_what_it_takes_away_in_a_query()
    {
        var constraint = LoweredSchemas
            .TableOf("module app; entity E { id: Int @primary; s: String @check(trim(s) != \"\") }")
            .TableConstraints!.Single();

        await Assert
            .That(PostgreSqlRenderer.Instance.CheckCondition(constraint))
            .StartsWith($"btrim(\"s\", {Blanks}");

        await Assert
            .That(SqliteRenderer.Instance.CheckCondition(constraint))
            .StartsWith("trim(\"s\", char(");
    }

    // What the module declares wins over the language, and a check calls none of it.
    [Test]
    [Arguments("function lower(value: String): String = \"lower\"", "")]
    [Arguments("function lower(value: String): String { value }", "")]
    [Arguments("", "function lower(value: String): String = \"lower\"")]
    public async Task A_function_of_the_module_by_the_name_is_refused(string beside, string apart)
    {
        var said = Said(beside, "rules { check(lower(s) == t) }", apart);

        await Assert.That(said).StartsWith("ORM374 'lower'");
        await Assert.That(said).Contains("'std.lower(…)'");
        await Assert.That(said).DoesNotContain("\n");

        await Assert.That(Said(beside, "rules { check(std.length(s) == n) }", apart)).IsEmpty();
    }

    [Test]
    [Arguments("s: String @check(lower(s) == \"a\")", "")]
    [Arguments("s: String @check(\"lower(s) == \\\"a\\\"\")", "")]
    [Arguments("s: Mail", "scalar Mail extending String @check(lower(s) == \"a\")")]
    public async Task It_is_refused_wherever_a_check_is_written(string member, string scalar)
    {
        const string Lower = "function lower(value: String): String = \"lower\"";

        var said = Said($"{Lower}\n{scalar}", "", "", member);

        await Assert.That(said).StartsWith("ORM374 'lower'");
        await Assert.That(said).DoesNotContain("\n");
    }

    [Test]
    [Arguments("in_zone(at, \"UTC\") == at")]
    [Arguments("octet_length(s) == 3")]
    [Arguments("own(s) == s")]
    [Arguments("app::own(s) == s")]
    public async Task No_other_function_is_taken(string condition)
    {
        var said = Said(
            "function own(value: String): String { value }",
            $"at: DateTime; rules {{ check({condition}) }}"
        );

        await Assert.That(said).StartsWith("ORM374 ");

        await Assert
            .That(said)
            .Contains("'upper', 'lower'")
            .Because("the message says what a check takes");
    }

    [Test]
    [Arguments("lower(s, s) == t", "ORM132", "'lower'")]
    [Arguments("lower() == s && n > 0", "ORM132", "'lower'")]
    [Arguments("lower(n) == s", "ORM132", "'lower' takes a String, not a Int")]
    [Arguments("lower(s) == n", "ORM132", "a value of type String cannot be compared")]
    [Arguments("lower(s) && n > 0", "ORM132", "String")]
    [Arguments("contains(s, n)", "ORM132", "'contains' looks for a text, not for a Int")]
    [Arguments("lower(missing) == s", "ORM031", "'missing'")]
    [Arguments("length(own(s)) == n", "ORM374", "'own' is not called")]
    [Arguments("lower(session.name) == s && n > 0", "ORM357", "session")]
    public async Task A_call_that_a_query_refuses_is_refused(
        string condition,
        string code,
        string reason
    )
    {
        var said = Said(
            "function own(value: String): String { value }",
            $"rules {{ check({condition}) }}"
        );

        await Assert.That(said).StartsWith(code);
        await Assert.That(said).Contains(reason);
        await Assert.That(said).DoesNotContain("\n");
    }

    // The form that is no more is told how it is written now, and not that the call is wrong.
    [Test]
    public async Task The_removed_form_of_a_check_takes_the_call_too() =>
        await Assert
            .That(Said("", "constraint check (lower(s) == t)"))
            .Contains("'check(lower(s) == t)' in 'rules'");

    // 'std::' was removed (105), and is told what to write wherever a check is read, once for each call.
    [Test]
    [Arguments("s: String", "rules { check(std::lower(s) == t) }", "")]
    [Arguments("s: String @check(std::lower(s) == \"a\")", "", "")]
    [Arguments("s: String @check(\"std::lower(s) == \\\"a\\\"\")", "", "")]
    [Arguments("s: Mail", "", "scalar Mail extending String @check(std::lower(s) == \"a\")")]
    public async Task The_removed_prefix_of_the_language_is_told_its_new_form(
        string member,
        string members,
        string scalar
    )
    {
        var said = Said(scalar, members, "", member);

        await Assert
            .That(said)
            .StartsWith("ORM105 'std::lower(s)' was removed; write 'std.lower(s)'");

        await Assert.That(said).DoesNotContain("\n");
    }

    [Test]
    public async Task A_removed_prefix_inside_another_is_written_anew_in_both() =>
        await Assert
            .That(Said("", "rules { check(std::contains(std::trim(s), \"a b\") || n > 0) }"))
            .IsEqualTo(
                "ORM105 'std::trim(s)' was removed; write 'std.trim(s)'\n"
                    + "ORM105 'std::contains(std::trim(s), \"a b\")' was removed; write 'std.contains(std.trim(s), \"a b\")'"
            );

    // No database ran a migration with it, as a check called nothing before.
    [Test]
    [Arguments("create entity E { id: Int @primary; s: String @check(std::lower(s) == s) }")]
    [Arguments(
        "create entity E { id: Int @primary; s: String; rules { check(std::lower(s) == s) } }"
    )]
    [Arguments(
        "create entity E { id: Int @primary; s: String }\nalter entity E { add check(std::lower(s) == s, name: \"c\") }"
    )]
    [Arguments(
        "create entity E { id: Int @primary; s: String }\nalter entity E { alter s: String @check(std::lower(s) == s) }"
    )]
    public async Task A_migration_is_told_the_new_form_too(string statements)
    {
        var said = Replay(statements);

        await Assert.That(said).StartsWith("ORM105 ");

        await Assert
            .That(said)
            .EndsWith("'std::lower(s)' was removed; write 'std.lower(s)'")
            .And.DoesNotContain("\n");
    }

    [Test]
    public async Task The_removed_prefix_of_a_duration_is_told_as_that_of_a_text()
    {
        var said = Said(
            "",
            "at: DateTime; other: DateTime; rules { check(at + std::minutes(5) > other) }"
        );

        await Assert
            .That(said)
            .IsEqualTo("ORM105 'std::minutes(5)' was removed; write 'std.minutes(5)'");
    }

    // The module of the scalar decides, and not that of the entity which has a member of it.
    [Test]
    public async Task A_scalar_of_another_module_keeps_its_call()
    {
        const string Scalars =
            "module shared\nscalar Code extending String @check(length(code) == 3, name: \"c\")";

        const string Entities =
            "module app\nfunction length(value: String): Int = \"length\"\nentity E { id: Int @primary; code: shared.Code }";

        var schemas = SchemaReader.ReadAll(
            [("a.goql", Scalars), ("b.goql", Entities)],
            NamingConvention.SnakeCase
        );

        await Assert
            .That(string.Join("\n", schemas.SelectMany(x => x.Diagnostics).Select(x => x.Message)))
            .IsEmpty();
    }

    [Test]
    [Arguments("rules { policy(lower(s) == \"a\") }")]
    [Arguments("rules { postgres::policy(length(s) == 3) }")]
    [Arguments("rules { index(s, where: length(s) == 3) }")]
    public async Task Other_rules_take_none_as_before(string rule)
    {
        var said = Said("", rule);

        await Assert.That(said).StartsWith("ORM374 ");
        await Assert.That(said).DoesNotContain("a check takes");
    }

    [Test]
    public async Task A_migration_says_which_function_it_calls()
    {
        const string Lower = "create function lower(value: String): String = \"lower\"\n";

        foreach (
            var rule in new[]
            {
                "s: String; t: String; rules { check({0}(s) == t) }",
                "s: String @check({0}(s) == s)",
            }
        )
        {
            var created = "create entity E { id: Int @primary; " + rule + " }";
            var alone = created.Replace("{0}", "lower", StringComparison.Ordinal);
            var qualified = created.Replace("{0}", "std.lower", StringComparison.Ordinal);

            await Assert.That(Replay(alone)).IsEmpty();
            await Assert.That(Replay(Lower + qualified)).IsEmpty();
            await Assert.That(Replay(Lower + alone)).Contains("'lower' is not called in");
        }

        const string Table = "create entity E { id: Int @primary; s: String; t: String }\n";
        const string Added = "alter entity E { add check(lower(s) == t, name: \"c\") }";

        await Assert.That(Replay(Table + Added)).IsEmpty();
        await Assert.That(Replay(Lower + Table + Added)).Contains("'lower' is not called in");
    }

    private static string Replay(string statements) =>
        Replayed.Said(Replayed.Run(TargetDatabase.Every, "create module app\n" + statements));

    private static string Said(
        string beside,
        string members,
        string apart = "",
        string member = "s: String"
    )
    {
        var schemas = SchemaReader.ReadAll(
            [
                (
                    "a.goql",
                    $"module app\n{beside}\nentity E {{ id: Int @primary; n: Int; t: String; {member}; {members} }}"
                ),
                ("b.goql", $"module app\n{apart}"),
            ],
            NamingConvention.SnakeCase
        );

        return string.Join(
            "\n",
            schemas.SelectMany(x => x.Diagnostics).Select(x => $"{x.Descriptor.Id} {x.Message}")
        );
    }
}
