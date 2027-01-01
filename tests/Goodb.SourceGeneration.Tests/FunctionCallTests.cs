using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What is wrong with a declaration or a call of a function of the database (042).</summary>
public sealed class FunctionCallTests
{
    private const string Schema = """
        module app

        entity E { id: Int @primary; name: String; note: String?; size: Long }

        function fold(value: String): String = "public.fold"
        function loose(value: String?): String? = "loose"
        """;

    [Test]
    [Arguments("\"\"")]
    [Arguments("\"a.b.c\"")]
    [Arguments("\".b\"")]
    [Arguments("\"a.\"")]
    [Arguments("\"a\tb\"")]
    [Arguments("\"a\u0001b\"")]
    [Arguments("\"a\u2028b\"")]
    [Arguments("\"a\u2029b\"")]
    [Arguments("\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"")]
    [Arguments("sqlite::\"a.b\"")]
    [Arguments("postgres::\"a\", \"b\"")]
    [Arguments("postgres::\"a\", postgres::\"b\"")]
    public async Task A_name_in_the_database_that_cannot_be_used_is_reported(string target)
    {
        var result = Run($"function f(x: String): String = {target};");

        await Assert.That(Ids(result)).Contains("ORM370");
    }

    // PostgreSQL has these as forms of its syntax alone, and a name in quotes is never one (#338).
    [Test]
    [Arguments("\"coalesce\"", "'a ?? b'")]
    [Arguments("\"COALESCE\"", "'a ?? b'")]
    [Arguments("postgres::\"coalesce\", sqlite::\"coalesce\"", "'a ?? b'")]
    [Arguments("\"pg_catalog.greatest\"", "'a > b ? a : b'")]
    [Arguments("postgres::\"trim\"", "'postgres::\"btrim\"'")]
    [Arguments("postgres::\"trim\"", "or 'trim(a)' for every white space")]
    [Arguments("postgres::\"current_timestamp\"", "write 'now()'")]
    [Arguments("postgres::\"localtimestamp\"", "write 'now() in zone tz'")]
    [Arguments("postgres::\"current_date\"", "write '(now() in zone tz).date'")]
    [Arguments("\"user\"", "'postgres::\"current_user\"'")]
    [Arguments("\"current_role\"", "'postgres::\"current_user\"'")]
    [Arguments("\"current_catalog\"", "'postgres::\"current_database\"'")]
    [Arguments("\"Coalesce\"", "as 'postgres::\"public.Coalesce\"'")]
    [Arguments("postgres::\"nullif\"", "'a == b ? null : a'")]
    [Arguments("postgres::\"grouping\"", "a function of your own")]
    public async Task A_name_that_is_syntax_of_PostgreSQL_is_reported_with_what_to_write(
        string target,
        string written
    )
    {
        var result = Run($"function f(x: String?, y: String): String = {target}");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM370"]);
        await Assert.That(Messages(result)).Contains("syntax of PostgreSQL");
        await Assert.That(Messages(result)).Contains(written);
    }

    [Test]
    [Arguments("cast")]
    [Arguments("coalesce")]
    [Arguments("current_catalog")]
    [Arguments("current_date")]
    [Arguments("current_role")]
    [Arguments("current_time")]
    [Arguments("current_timestamp")]
    [Arguments("greatest")]
    [Arguments("grouping")]
    [Arguments("json_array")]
    [Arguments("json_arrayagg")]
    [Arguments("json_exists")]
    [Arguments("json_objectagg")]
    [Arguments("json_query")]
    [Arguments("json_scalar")]
    [Arguments("json_serialize")]
    [Arguments("json_table")]
    [Arguments("json_value")]
    [Arguments("least")]
    [Arguments("localtime")]
    [Arguments("localtimestamp")]
    [Arguments("merge_action")]
    [Arguments("nullif")]
    [Arguments("treat")]
    [Arguments("trim")]
    [Arguments("user")]
    [Arguments("xmlattributes")]
    [Arguments("xmlconcat")]
    [Arguments("xmlelement")]
    [Arguments("xmlforest")]
    [Arguments("xmlnamespaces")]
    [Arguments("xmlparse")]
    [Arguments("xmlpi")]
    [Arguments("xmlroot")]
    [Arguments("xmlserialize")]
    [Arguments("xmltable")]
    public async Task Every_name_that_is_syntax_alone_is_refused(string name)
    {
        var result = Run($"function f(x: String): String = postgres::\"{name}\"");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM370"]);
    }

    [Test]
    [Arguments("\"coalesce\"", true)]
    [Arguments("postgres::\"coalesce\"", false)]
    [Arguments("\"pg_catalog.coalesce\"", false)]
    public async Task The_name_of_SQLite_is_said_only_where_the_name_serves_it(
        string target,
        bool isSaid
    )
    {
        var result = Run($"function f(x: String?, y: String): String = {target}");

        await Assert.That(Messages(result).Contains("sqlite::\"coalesce\"")).IsEqualTo(isSaid);
    }

    [Test]
    [Arguments("trim", "and one of SQLite as 'sqlite::\"trim\"'")]
    [Arguments("nullif", "and one of SQLite as 'sqlite::\"nullif\"'")]
    [Arguments("current_date", "and one of SQLite as 'sqlite::\"current_date\"'")]
    [Arguments(
        "greatest",
        "and one that the application registers with SQLite as 'sqlite::\"greatest\"'"
    )]
    [Arguments("cast", "and one that the application registers with SQLite as 'sqlite::\"cast\"'")]
    [Arguments("user", "and one that the application registers with SQLite as 'sqlite::\"user\"'")]
    public async Task The_name_of_SQLite_says_whether_SQLite_has_it(string name, string said)
    {
        var result = Run($"function f(x: String): String = \"{name}\"");

        await Assert.That(Messages(result)).Contains(said);
    }

    [Test]
    [Arguments("sqlite::\"coalesce\"")]
    [Arguments("postgres::\"public.first_of\", sqlite::\"coalesce\"")]
    [Arguments("\"public.coalesce\"")]
    [Arguments("\"substring\"")]
    [Arguments("\"pg_catalog.position\"")]
    [Arguments("\"overlay\"")]
    public async Task A_name_that_a_database_has_as_a_function_is_none_of_them(string target)
    {
        var result = Run($"function f(x: String?, y: String): String = {target}");

        await Assert.That(Ids(result)).IsEmpty();
    }

    [Test]
    public async Task A_name_in_what_is_no_database_is_reported()
    {
        var result = Run("function f(x: String): String = mysql::\"a\"");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM380"]);
        await Assert.That(Messages(result)).Contains("'postgres' and 'sqlite'");
    }

    [Test]
    public async Task A_name_that_is_syntax_of_PostgreSQL_is_not_reported_for_no_database()
    {
        var result = Run("function f(x: String?, y: String): String = mysql::\"coalesce\"");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM380"]);
    }

    // What a name has to be, and how many a function has, is asked of the databases that exist (#347).
    [Test]
    [Arguments("mysql::\"coalesce\", sqlite::\"coalesce\"")]
    [Arguments("sqlite::\"a\", mysql::\"a\"")]
    [Arguments("mysql::\"a\", \"b\"")]
    [Arguments("mysql::\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"")]
    public async Task A_database_that_does_not_exist_is_all_that_is_said(string target)
    {
        var result = Run(
            $"function f(x: String?, y: String): String = {target}\nquery q() {{ select f(\"a\", \"b\") }}"
        );

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM380"]);
        await Assert.That(result.Results.Single().Exception).IsNull();
    }

    [Test]
    [Arguments("function std(): Int = \"a\"")]
    [Arguments("function select(): Int = \"a\"")]
    [Arguments("alias Word = String; function Word(): Int = \"a\"")]
    public async Task A_name_that_something_else_has_is_reported(string declaration)
    {
        var result = Run(declaration);

        await Assert.That(Ids(result)).Contains("ORM371");
    }

    [Test]
    [Arguments("query q() { from fold in E select fold }")]
    [Arguments("query q() { from e in E let fold = e.id; select { fold } }")]
    [Arguments("query q(fold: Int) { from e in E where e.id == fold select e }")]
    public async Task A_name_of_a_unit_that_a_function_has_is_reported(string unit)
    {
        var result = Run(unit);

        await Assert.That(result.Diagnostics).IsNotEmpty();
        await Assert.That(Messages(result)).Contains("fold");
    }

    [Test]
    [Arguments("mutation m(id: Int) { delete E fold where fold.id == id }", "ORM064")]
    [Arguments(
        "mutation m(id: Int) { update E fold where fold.id == id set { fold.size = 1 } }",
        "ORM064"
    )]
    [Arguments(
        "mutation m() { insert E fold { fold.id = 1; fold.name = \"a\"; fold.size = 1 } }",
        "ORM064"
    )]
    [Arguments("query q() { from fold in E select fold }", "ORM064")]
    public async Task A_row_with_the_name_of_a_function_is_reported_in_every_unit(
        string unit,
        string expected
    )
    {
        var result = Run(unit);

        await Assert.That(Ids(result)).IsEquivalentTo([expected]);
        await Assert.That(Messages(result)).Contains("a function of the module has it");
    }

    // The declaration alone is reported: the generator must not fall over a call that has no meaning.
    [Test]
    [Arguments("query q() { select broken(\"a\") }")]
    [Arguments("query q() { select { a = broken(\"a\"); b = fold(\"a\") } }")]
    [Arguments("query q() { from e in E select { a = broken(e.name) } }")]
    [Arguments(
        "mutation q(id: Int) { update E e where e.id == id set { e.name = broken(e.name) } }"
    )]
    public async Task A_call_of_a_function_that_was_refused_generates_no_unit(string unit)
    {
        var result = Run($"function broken(x: String): E = \"broken\"\n{unit}");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM370"]);
        await Assert.That(result.Results.Single().Exception).IsNull();

        await Assert.That(result.GeneratedTrees.Any(x => x.ToString().Contains("> Q("))).IsFalse();
    }

    [Test]
    [Arguments("List<String?>")]
    [Arguments("Map<String?, Int>")]
    [Arguments("Map<String, Int?>")]
    public async Task A_collection_of_what_can_be_null_is_reported(string type)
    {
        var result = Run($"function f(x: {type}): String = \"f\"");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM370"]);
        await Assert.That(Messages(result)).Contains("'?'");
    }

    [Test]
    [Arguments("List<Label>", "List<String>")]
    [Arguments("Set<Label>", "Set<String>")]
    [Arguments("Map<Label, Size>", "Map<String, Int>")]
    public async Task An_alias_inside_of_a_collection_is_the_type_it_names(
        string declared,
        string given
    )
    {
        var result = Run(
            $$"""
            alias Label = String
            alias Size = Int
            function f(x: {{declared}}): Int = "f"
            query q(x: {{given}}) { select f(x) }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("List<Label>")]
    [Arguments("Map<Label, Int>")]
    public async Task A_broken_alias_inside_of_a_collection_is_reported_where_it_is_declared(
        string type
    )
    {
        var result = Run($"alias Label = Missing\nfunction f(x: {type}): Int = \"f\"");

        await Assert.That(Ids(result)).IsNotEmpty();
        await Assert.That(Ids(result)).DoesNotContain("ORM370");
    }

    [Test]
    public async Task Each_type_that_cannot_be_used_is_reported_at_once()
    {
        var result = Run("function f(x: E, y: E): E = \"f\"");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM370", "ORM370", "ORM370"]);
    }

    [Test]
    [Arguments("missing(e.name)", "'missing'")]
    [Arguments("other::fold(e.name)", "'other.fold'")]
    [Arguments("today()", "'today'")]
    public async Task A_call_of_a_function_that_is_not_declared_is_reported(
        string call,
        string named
    )
    {
        var result = Run($"query q() {{ from e in E select {{ f = {call} }} }}");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM372"]);
        await Assert.That(Messages(result)).Contains(named);
    }

    [Test]
    [Arguments("fold()")]
    [Arguments("fold(e.name, e.name)")]
    [Arguments("fold(e.id)")]
    [Arguments("fold(e.note)")]
    [Arguments("fold(loose(e.name))")]
    public async Task An_argument_that_the_function_does_not_take_is_reported(string call)
    {
        var result = Run($"query q() {{ from e in E select {{ f = {call} }} }}");

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM373"]);
    }

    [Test]
    [Arguments("entity F { id: Int @primary; name: String @check(fold(name) != \"\") }")]
    public async Task A_call_in_a_definition_is_reported_with_its_reason(string entity)
    {
        var result = Run(entity);

        await Assert.That(Ids(result)).Contains("ORM374");
        await Assert.That(Messages(result)).Contains("the same result every time");
    }

    // '@default' takes one (066), so the refusal names the annotation that does not.
    [Test]
    public async Task A_call_in_another_annotation_is_refused_by_its_name()
    {
        var result = Run("entity F { id: Int @primary; name: String @max_length(fold(\"a\")) }");

        await Assert.That(Messages(result)).Contains("'fold' is not called in '@max_length'");
    }

    [Test]
    [Arguments("query q() { select fold(\"a\") where true }")]
    [Arguments("query q() { select distinct fold(\"a\") }")]
    [Arguments("query q() { select { } }")]
    public async Task A_query_without_from_that_uses_a_row_form_is_reported(string unit)
    {
        var result = Run(unit);

        await Assert.That(Ids(result)).Contains("ORM375");
    }

    [Test]
    [Arguments("query q(x: String) { from e in E where fold(e.name) == fold(x) select e }")]
    [Arguments("query q() { from e in E order by fold(e.name) select { f = fold(e.name) } }")]
    [Arguments("query q() { from e in E select { f = loose(e.note) } }")]
    [Arguments("query q() { from e in E where loose(e.note) is null select e }")]
    [Arguments("query q(x: String) { select fold(x) }")]
    [Arguments("query q(x: String) { select { a = fold(x); b = loose(x) } }")]
    public async Task A_call_that_the_declaration_allows_builds(string unit)
    {
        var result = Run(unit);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_declaration_that_is_not_finished_leaves_the_function_after_it()
    {
        var result = Run(
            """
            function a(x: String) String = "a"
            function b(): String = "b"
            query q() { select b() }
            """
        );

        await Assert.That(Ids(result)).DoesNotContain("ORM372");
        await Assert.That(Ids(result)).IsNotEmpty();
    }

    private static IEnumerable<string> Ids(GeneratorDriverRunResult result) =>
        result.Diagnostics.Select(x => x.Id);

    private static string Messages(GeneratorDriverRunResult result) =>
        string.Join(
            '\n',
            result.Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
        );

    private static GeneratorDriverRunResult Run(string rest) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{rest}"))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
