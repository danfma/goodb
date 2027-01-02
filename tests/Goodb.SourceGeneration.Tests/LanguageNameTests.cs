using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// What the names of the language (105) leave to who declares: those of a function are free, and <c>std</c>,
/// <c>session</c> and <c>pg</c> name nothing that a <c>.</c> may follow.
/// </summary>
public sealed class LanguageNameTests
{
    private const string Schema = """
        module app

        session tenant: Int

        entity Post {
          id: Int @primary
          title: String
          at: DateTime
          tenant: Int
        }

        """;

    // Another file of the module may declare a 'now', which is not read where the annotation is.
    [Test]
    public async Task The_old_clock_of_a_default_is_told_with_the_one_of_the_language()
    {
        var diagnostics = Filled.DiagnosticsOfSchemas(
            (
                "schema/a.goql",
                "module app\nentity Item { id: Int @primary; at: DateTime @default(std::now()) }"
            ),
            ("schema/b.goql", "module app\nfunction now(): DateTime = \"own_now\"")
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("ORM105");
        await Assert.That(diagnostics[0]).Contains("write 'std.now()'");
    }

    [Test]
    [Arguments("query q(#: String) { from p in Post where p.title == # select p }")]
    [Arguments("query q() { from # in Post select # }")]
    [Arguments("query q() { from p in Post let # = p.title where # == \"a\" select p }")]
    [Arguments(
        "mutation m() { insert Post # { #.id = 1; #.title = \"a\"; #.at = now(); #.tenant = 1 } }"
    )]
    [Arguments(
        "mutation m() { with # = (delete Post p where p.id == 1 returning p.title); update Post p where p.id == 2 set { p.title = # } }"
    )]
    [Arguments("query q() { select { n = count(from # in Post where #.id > 1) } }")]
    public async Task A_name_before_a_point_is_kept_for_the_language(string unit)
    {
        foreach (var name in new[] { "std", "session", "pg" })
        {
            var refused = Filled.Diagnostics(Schema, unit.Replace("#", name));

            await Assert
                .That(refused.Where(x => x.StartsWith("ORM064 ", System.StringComparison.Ordinal)))
                .IsNotEmpty();
            await Assert.That(refused[0]).Contains($"'{name}.' starts a name of the language");
        }
    }

    [Test]
    [Arguments("std")]
    [Arguments("session")]
    [Arguments("pg")]
    public async Task A_parameter_of_a_function_has_no_name_of_the_language(string name)
    {
        var refused = Filled.Diagnostics(
            Schema + $"function f({name}: Int): Int {{ {name} + 1 }}\n"
        );

        await Assert.That(refused.Single()).Contains($"'{name}.' starts a name of the language");
    }

    // A policy calls no function (042, 066), and a check those of a text alone (124).
    [Test]
    [Arguments("check(in_zone(at, \"UTC\") == in_zone(at, \"UTC\"))")]
    [Arguments("check(std.in_zone(at, \"UTC\") == std.in_zone(at, \"UTC\"))")]
    [Arguments("postgres::policy(lower(title) == \"a\")")]
    public async Task What_a_rule_does_not_call_is_refused_once(string rule)
    {
        var schema =
            $"module app\nentity A {{ id: Int @primary; title: String; at: DateTime; rules {{ {rule} }} }}";

        var refused = Filled.Diagnostics(schema);

        await Assert.That(string.Join("\n", refused.Skip(1))).IsEqualTo(string.Empty);
        await Assert.That(refused).IsNotEmpty();
    }

    [Test]
    [Arguments("std")]
    [Arguments("session")]
    [Arguments("pg")]
    public async Task A_module_has_no_name_of_the_language(string name)
    {
        var refused = Filled.DiagnosticsOfSchemas(
            ("schema/a.goql", $"module {name}\nentity A {{ id: Int @primary }}")
        );

        await Assert.That(refused.Single()).StartsWith("ORM064 ");
    }

    // What a function is called is a name like any other where no '(' follows it.
    [Test]
    [Arguments("trim")]
    [Arguments("length")]
    [Arguments("contains")]
    [Arguments("now")]
    [Arguments("has_key")]
    public async Task The_name_of_a_function_is_free(string name)
    {
        var schema = $"module {name}\nentity A {{ id: Int @primary; {name}: String }}";

        const string units = """
            query q(#: String) { from a in A where a.# == # && trim(a.#) == # select { a.#; size = length(a.#) } }
            query r() { from # in A let x = trim(#.#) where x == "a" select # }
            """;

        await Assert.That(Filled.Diagnostics(schema, units.Replace("#", name))).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units.Replace("#", name))).IsEmpty();
    }

    [Test]
    [Arguments("", "now()", "now()")]
    [Arguments("", "std.now()", "now()")]
    [Arguments("function now(): DateTime = \"other_clock\"", "now()", "\"other_clock\"()")]
    [Arguments("function now(): DateTime = \"other_clock\"", "std.now()", "DEFAULT now()")]
    public async Task A_default_takes_the_clock_unless_the_module_has_its_own(
        string declared,
        string call,
        string sql
    )
    {
        var schema =
            $"module app\n{declared}\nentity A {{ id: Int @primary; at: DateTime @default({call}) }}";

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(Filled.Generated(schema, string.Empty)).Contains(sql);
    }

    [Test]
    [Arguments("", "index(lower(title))", "(lower(\"title\"))")]
    [Arguments("", "unique(upper(title))", "(upper(\"title\"))")]
    [Arguments("", "index(length(title))", "(length(\"title\"))")]
    [Arguments("", "index(std.lower(title))", "(lower(\"title\"))")]
    [Arguments(
        "function lower(value: String): String = \"other_lower\"",
        "index(lower(title))",
        "other_lower"
    )]
    [Arguments(
        "function lower(value: String): String = \"other_lower\"",
        "index(std.lower(title))",
        "(lower(\"title\"))"
    )]
    public async Task An_index_has_a_function_of_the_language_as_a_key(
        string declared,
        string rule,
        string sql
    )
    {
        var schema =
            $"module app\n{declared}\nentity A {{ id: Int @primary; title: String; rules {{ {rule} }} }}";

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(Filled.Generated(schema, string.Empty)).Contains(sql);
    }

    [Test]
    [Arguments("index(contains(title, \"a\"))")]
    [Arguments("index(now())")]
    [Arguments("index(std.later(title))")]
    [Arguments("index(lower(id))")]
    public async Task What_is_no_key_is_refused_once(string rule)
    {
        var schema =
            $"module app\nentity A {{ id: Int @primary; title: String; rules {{ {rule} }} }}";

        await Assert.That(Filled.Diagnostics(schema)).Count().IsEqualTo(1);
    }

    private const string Meeting = """
        module app

        session id: Int

        entity Session { id: Int @primary }

        entity Meeting {
          id: Int @primary
          session: Session
          other: Int
          rules { # }
        }

        """;

    // 'session.id' would be two things in the rules of the entity that has the member, and is one in a unit.
    [Test]
    [Arguments("index(session.id)")]
    [Arguments("unique(session.id, other)")]
    [Arguments("postgres::policy(session.id == other)")]
    public async Task A_member_called_session_is_named_whole_in_the_rules_of_its_entity(string rule)
    {
        var refused = Filled.Diagnostics(Meeting.Replace("#", rule));

        await Assert.That(refused.Single()).Contains("rename the member");
        await Assert.That(refused[0]).Contains("@column(");
    }

    [Test]
    public async Task A_member_called_session_is_read_in_a_unit()
    {
        var schema = Meeting.Replace("#", "index(session, other)");

        const string unit =
            "query q() { from m in Meeting where m.session.id == session.id select m }";

        await Assert.That(Filled.Diagnostics(schema, unit)).IsEmpty();
    }

    [Test]
    [Arguments("select { p.id; p.title.Length }", "length = length(p.title)")]
    [Arguments(
        "group p by p.title.Length into g select { n = count(g) }",
        "length = length(p.title)"
    )]
    [Arguments("select { p.id; size = p.title.Length }", "write 'length(p.title)'")]
    public async Task A_length_without_a_name_is_told_with_the_name_that_it_had(
        string clause,
        string text
    )
    {
        var refused = Filled.Diagnostics(Schema, $"query q() {{ from p in Post {clause} }}");

        await Assert.That(refused.Single()).StartsWith("ORM105 ");
        await Assert.That(refused[0]).Contains(text);
    }
}
