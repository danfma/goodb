using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>select</c> takes a value alone (127), with the SQL of the list that has it.</summary>
public sealed class SelectedMemberFormTests
{
    private const string Schema = """
        module app

        entity Team { id: Int @primary; name: String }
        entity User { id: Int @primary; email: String; nick: String?; team: Team; home: Team?; tags: Set<String> }
        """;

    private const string SignatureOfAList =
        "ValueTask<global::System.Collections.Generic.IReadOnlyList<{0}>> Q(";

    [Test]
    [Arguments("select u.email", "select { u.email }", "string")]
    [Arguments("select u.nick", "select { u.nick }", "string?")]
    [Arguments("select distinct u.email", "select distinct { u.email }", "string")]
    [Arguments("select distinct -u.id", "select distinct { value = -u.id }", "int")]
    [Arguments("select distinct !(u.id > 0)", "select distinct { value = !(u.id > 0) }", "bool")]
    [Arguments("select distinct 1", "select distinct { value = 1 }", "int")]
    [Arguments("select distinct \"x\"", "select distinct { value = \"x\" }", "string")]
    [Arguments("order by u.id select u.email", "order by u.id select { u.email }", "string")]
    [Arguments("select u.team.name", "select { u.team.name }", "string")]
    [Arguments("select u.home.name", "select { u.home.name }", "string?")]
    [Arguments("select u.team", "select { u.team }", "TeamKey")]
    [Arguments(
        "join t in Team on t.id == u.id select t.name",
        "join t in Team on t.id == u.id select { t.name }",
        "string"
    )]
    [Arguments(
        "left join t in Team on t.id == u.id select t?.name",
        "left join t in Team on t.id == u.id select { t?.name }",
        "string?"
    )]
    [Arguments("select length(u.email) + 1", "select { value = length(u.email) + 1 }", "int")]
    [Arguments("select lower(u.email)", "select { value = lower(u.email) }", "string")]
    [Arguments("select u.id * 2", "select { value = u.id * 2 }", "int")]
    [Arguments("select u.nick ?? \"\"", "select { value = u.nick ?? \"\" }", "string")]
    [Arguments("select (u.id + 1) * 2", "select { value = (u.id + 1) * 2 }", "int")]
    [Arguments("let n = u.id + 1 select n", "let n = u.id + 1 select { n }", "int")]
    [Arguments(
        "group u by u.team.name into g select g.name",
        "group u by u.team.name into g select { g.name }",
        "string"
    )]
    [Arguments(
        "group u by u.team.name into g select count(g)",
        "group u by u.team.name into g select { value = count(g) }",
        "int"
    )]
    public async Task A_value_alone_has_the_sql_of_its_list(string alone, string list, string type)
    {
        await Assert.That(Messages(Unit(alone))).IsEmpty();
        await Assert.That(Messages(Unit(list))).IsEmpty();
        await Assert.That(Sql(Unit(alone))).IsNotEmpty().And.IsEqualTo(Sql(Unit(list)));
        await Assert.That(Method(Unit(alone))).Contains(SignatureOfAList.Replace("{0}", type));
        await Assert.That(Generated(Unit(alone))).DoesNotContain("QResult");

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{Unit(alone)}", string.Empty))
            .IsEmpty();
    }

    [Test]
    public async Task A_collection_of_values_alone_is_one_list_of_each_row()
    {
        await Assert.That(Messages(Unit("select u.tags"))).IsEmpty();

        await Assert
            .That(Sql(Unit("select u.tags")))
            .IsNotEmpty()
            .And.IsEqualTo(Sql(Unit("select { u.tags }")));

        await Assert
            .That(Method(Unit("select u.tags")))
            .Contains("IReadOnlyList<global::System.Collections.Generic.IReadOnlySet<string>>> Q(");
    }

    [Test]
    [Arguments("where u.id == 1 select one u.email", "ValueTask<string?> Q(")]
    [Arguments("where u.id == 1 select one u.team.name", "ValueTask<string?> Q(")]
    [Arguments("where u.id == 1 select one u.id + 1", "ValueTask<int?> Q(")]
    public async Task One_gives_the_value_or_null(string rest, string method)
    {
        await Assert.That(Messages(Unit(rest))).IsEmpty();
        await Assert.That(Method(Unit(rest))).Contains(method);
    }

    [Test]
    public async Task A_stream_gives_each_value()
    {
        var unit = "stream query q() { from u in User select u.nick }";

        await Assert.That(Messages(unit)).IsEmpty();
        await Assert.That(Method(unit)).Contains("IAsyncEnumerable<string?> Q(");
    }

    [Test]
    [Arguments("u.nick", "u.nick")]
    [Arguments("u.home.name", "u.home.name")]
    [Arguments("lower(u.nick)", "name = lower(u.nick)")]
    public async Task One_of_a_value_that_may_be_missing_is_told_the_list(
        string value,
        string written
    )
    {
        var messages = Messages(Unit($"where u.id == 1 select one {value}"));

        await Assert.That(messages).Count().IsEqualTo(1);

        await Assert
            .That(messages[0])
            .StartsWith("ORM150 ")
            .And.Contains($"write 'select one {{ {written} }}'");
    }

    [Test]
    [Arguments("u.email", "select { u.email }")]
    [Arguments("lower(u.email)", "select { name = … }")]
    public async Task A_view_takes_no_value_alone(string value, string written)
    {
        var messages = Messages($"view V {{ from u in User select {value} }}");

        await Assert
            .That(messages.Single(x => x.StartsWith("ORM001", System.StringComparison.Ordinal)))
            .Contains($"a view selects the row or a record, not a value alone; write '{written}'");
    }

    [Test]
    [Arguments("u.email")]
    [Arguments("lower(u.email)")]
    public async Task Into_builds_nothing_of_a_value_alone(string value)
    {
        var messages = Messages(Unit($"select {value} into Tests.Name"));

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("ORM059 ");
    }

    [Test]
    public async Task A_parameter_named_distinct_subtracts_after_select()
    {
        var unit = "query q(distinct: Int) { from u in User select distinct - u.id }";

        await Assert.That(Messages(unit)).IsEmpty();

        await Assert
            .That(Method(unit))
            .Contains("ValueTask<global::System.Collections.Generic.IReadOnlyList<int>> Q(");
    }

    [Test]
    public async Task A_name_that_is_none_is_still_told_to_have_the_row() =>
        await Assert
            .That(Messages(Unit("select email")).Single())
            .Contains("or 'u.email' for a member");

    // The form that was removed is still told apart.
    [Test]
    public async Task A_member_with_no_alias_before_its_dot_is_the_removed_form()
    {
        var messages = Messages("query q() { from u in User where .id == 1 select u }");

        await Assert.That(messages[0]).StartsWith("ORM020 ");
    }

    private static string Unit(string rest) => $"query q() {{ from u in User {rest} }}";

    private static string Sql(string unit) =>
        string.Join(
            "\n",
            Regex.Matches(Generated(unit), "SELECT (?!\"id\", ).*").Select(x => x.Value)
        );

    private static string Method(string unit) =>
        Regex.Match(Generated(unit), @"public .* Q\(").Value;

    private static string Generated(string unit) =>
        string.Join("\n", Run(unit).GeneratedTrees.Select(x => x.ToString()));

    private static string[] Messages(string unit) =>
        [
            .. Run(unit)
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];

    private static GeneratorDriverRunResult Run(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
