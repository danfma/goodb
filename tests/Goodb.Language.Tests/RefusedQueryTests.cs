using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// A mutation takes no query as a value. That is all that is said of one: what is left of it is no assignment (242).
public sealed class RefusedQueryTests
{
    private const string Schema =
        "module app; entity Holder { id: Int @primary; name: String; note: String?; count: Int } "
        + "entity Payment { id: Int @primary; code: String }\n";

    private const string Query = "(from p in Payment take 1 select p.code)";

    private const string Update = "update Holder h where h.id == 1 set { ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments($"h.name = {Query}")]
    [Arguments($"h.name = {Query} ?? h.name")]
    [Arguments($"h.name = h.name ?? {Query}")]
    [Arguments($"h.name = {Query} == \"a\" ? \"b\" : \"c\"")]
    [Arguments($"h.name = ({Query})")]
    [Arguments($"h.name = h.name.Replace({Query}, \"a\")")]
    [Arguments($"h.name = {Query} as String")]
    [Arguments($"h.name = {Query} is null ? \"a\" : \"b\"")]
    [Arguments($"h.count = {Query}.Length")]
    [Arguments($"h.count = {Query}.Count()")]
    [Arguments($"h.count = ({Query} ?? h.name).Count()")]
    [Arguments($"h.count = h.name.Replace({Query}, \"a\").Count()")]
    [Arguments($"h.count = -{Query}")]
    [Arguments($"h.count += {Query}")]
    [Arguments($"h.note ??= {Query}")]
    [Arguments($"h.name[{Query}] = \"a\"")]
    [Arguments("h.name = (from p in Payment select { p.code; p.id })")]
    [Arguments("h.name = (from p in Payment where (p.id == 1) select (p.code))")]
    [Arguments($"h.name = {Query}; h.count = 1")]
    [Arguments($"h.name = {Query}\n h.count = 1")]
    public async Task A_query_that_is_assigned_tells_one_error(string assignments)
    {
        await Assert
            .That(ErrorsOf($"{Update}{assignments} }}"))
            .IsEquivalentTo(["ORM140 at 'from'"]);
    }

    [Test]
    [Arguments("h.count = count(from p in Payment)", "count")]
    [Arguments("h.count = count(from p in Payment where p.id == 1) + h.count", "count")]
    [Arguments("h.count = max(from p in Payment select p.id) ?? 1", "max")]
    [Arguments("h.count = sum(h.name.each.x) is null ? 1 : 2", "sum")]
    public async Task An_aggregate_of_a_query_tells_one_error(string assignment, string function)
    {
        await Assert
            .That(
                ErrorsOf(
                    $"update Holder h matched by h.id == 1 {{ {assignment} }} else insert {{ h.name = \"a\"; h.count = 1 }}"
                )
            )
            .IsEquivalentTo([$"ORM612 at '{function}'"]);
    }

    [Test]
    [Arguments("h.count = count(distinct from p in Payment select p.id)", "ORM610 at 'distinct'")]
    [Arguments("h.count = h.id in (from p in Payment select p.id) ? 1 : 2", "ORM001 at '('")]
    public async Task A_query_where_no_query_would_take_it_tells_one_error(
        string assignment,
        string expected
    )
    {
        await Assert.That(ErrorsOf($"{Update}{assignment} }}")).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments($"insert Holder h {{ h.id = 1; h.name = {Query}; h.count = 1 }}")]
    [Arguments($"insert Holder h {{ h.id = 1; h.name = {Query}; h.count = 1 }} returning h.id")]
    [Arguments(
        $"insert Holder h matched by h.id {{ h.id = 1; h.name = \"a\"; h.count = 1 }} else update {{ h.name = {Query} }}"
    )]
    [Arguments(
        $"insert Holder h matched by h.id {{ h.id = 1; h.name = {Query}; h.count = 1 }} else update {{ h.count = 1 }}"
    )]
    [Arguments(
        $"update Holder h matched by h.id == 1 {{ h.name = {Query} }} else insert {{ h.name = \"a\"; h.count = 1 }}"
    )]
    [Arguments(
        $"update Holder h matched by h.id == 1 {{ h.count = 1 }} else insert {{ h.name = {Query}; h.count = 1 }}"
    )]
    [Arguments(
        $"update Holder h matched by h.id == {Query} {{ h.count = 1 }} else insert {{ h.name = \"a\"; h.count = 1 }}"
    )]
    [Arguments(
        $"with x = ({Update}h.name = {Query} }} returning one h.id); delete Holder k where k.id == x"
    )]
    [Arguments($"atomic {{ {Update}h.name = {Query} }} }}")]
    [Arguments($"update Holder h where h.name == {Query} && h.id == 1 set {{ h.count = 1 }}")]
    [Arguments($"delete Holder h where h.name == {Query}")]
    public async Task Every_place_of_a_mutation_that_takes_a_value_tells_one_error(string command)
    {
        await Assert.That(ErrorsOf(command)).IsEquivalentTo(["ORM140 at 'from'"]);
    }

    [Test]
    [Arguments($"if h.name == {Query} {{ h.count = 2 }}", "ORM093 at 'from'")]
    [Arguments("if h.id == count(from p in Payment) { h.count = 2 }", "ORM093 at 'count'")]
    public async Task The_condition_of_an_upsert_tells_its_own_error(string rest, string expected)
    {
        var errors = ErrorsOf(
            "insert Holder h matched by h.id { h.id = 1; h.name = \"a\"; h.count = 1 } else update "
                + rest
        );

        await Assert.That(errors).IsEquivalentTo([expected]);
    }

    // 'returning' takes what is of the row, and 'with' a command: neither reads the query as anything else.
    [Test]
    [Arguments($"{Update}h.count = 1 }} returning {Query}", "ORM140 at 'from'")]
    [Arguments($"{Update}h.count = 1 }} returning {{ h.id; {Query} }}", "ORM140 at 'from'")]
    [Arguments($"with x = {Query}; delete Holder h where h.name == x", "ORM001 at 'from'")]
    [Arguments($"let x = {Query}; delete Holder h where h.name == x", "ORM001 at 'let'")]
    public async Task A_query_where_no_value_is_taken_tells_one_error(
        string command,
        string expected
    )
    {
        await Assert.That(string.Join(", ", ErrorsOf(command))).IsEqualTo(expected);
    }

    [Test]
    [Arguments($"h.name = {Query} h.count = 1", "ORM655 at ' '")]
    [Arguments($"h.name = {Query} ?? h.name h.count = 1", "ORM655 at ' '")]
    [Arguments($"h.name = {Query}, h.count = 1", "ORM656 at ','")]
    [Arguments($"h.name = {Query}; h.nope = 1", "ORM011 at 'nope'")]
    [Arguments($"h.name = {Query}; count = 1", "ORM024 at 'count'")]
    [Arguments($"h.name = {Query} ?? {Query}", "ORM140 at 'from'")]
    public async Task What_is_wrong_after_the_query_is_still_told(string assignments, string second)
    {
        await Assert
            .That(ErrorsOf($"{Update}{assignments} }}"))
            .IsEquivalentTo(["ORM140 at 'from'", second]);
    }

    // The unit around it is closed, as an editor writes the braces in pairs.
    [Test]
    [Arguments("(from p")]
    [Arguments("(from p)")]
    [Arguments("(from p i")]
    [Arguments("(from p in")]
    [Arguments("(from p in Payment select p.code")]
    [Arguments("(from p in Payment select p.code; h.count = (1)")]
    [Arguments("(from p in Payment select { p.code }")]
    public async Task A_query_without_its_end_tells_one_error_and_leaves_the_next_unit_alone(
        string query
    )
    {
        var errors = ErrorsOf(
            $"{Update}h.name = {query} }} }}\nmutation n() {{ delete Holder h where h.nope == 1"
        );

        await Assert.That(errors).IsEquivalentTo(["ORM140 at 'from'", "ORM011 at 'nope'"]);
    }

    [Test]
    [Arguments($"{Update}h.name = ", "ORM140 at 'from'", Query)]
    [Arguments($"{Update}h.note ??= ", "ORM140 at 'from'", Query)]
    [Arguments(
        "update Holder h matched by h.id == 1 { h.count = count",
        "ORM612 at 'count'",
        "(from p in Payment select p.id)"
    )]
    [Arguments("insert Holder h { h.name = ", "ORM140 at 'from'", Query)]
    [Arguments("insert Holder h matched by h.id { h.name = ", "ORM140 at 'from'", Query)]
    [Arguments("update Holder h matched by h.id == 1 { h.name = ", "ORM140 at 'from'", Query)]
    [Arguments($"with x = ({Update}h.name = ", "ORM140 at 'from'", Query)]
    [Arguments("delete Holder h where h.name == ", "ORM140 at 'from'", Query)]
    public async Task A_file_that_ends_anywhere_in_the_query_tells_one_error(
        string before,
        string expected,
        string query
    )
    {
        for (var length = "(from p".Length; length <= query.Length; length++)
        {
            var written = before + query[..length];

            await Assert
                .That(ErrorsOf(written, isClosed: false))
                .IsEquivalentTo([expected])
                .Because(written);
        }
    }

    // The 'else' may follow where the text ends, but not where something else follows the block.
    [Test]
    [Arguments($"insert Holder h matched by h.id {{ h.name = {Query} }}")]
    [Arguments($"update Holder h matched by h.id == 1 {{ h.name = {Query} }}")]
    public async Task An_upsert_is_asked_for_its_else_unless_the_text_ends(string upsert)
    {
        await Assert.That(ErrorsOf(upsert, isClosed: false)).IsEquivalentTo(["ORM140 at 'from'"]);

        await Assert
            .That(ErrorsOf(upsert))
            .IsEquivalentTo(["ORM140 at 'from'", "ORM590 at 'matched'"]);
    }

    [Test]
    [Arguments($"h.name = {Query} ?? h.|", "note")]
    [Arguments($"h.name = {Query}; h.|", "count")]
    [Arguments($"h.name = {Query} == h.| ? \"a\" : \"b\"", "note")]
    public async Task What_follows_the_query_is_completed(string assignments, string member)
    {
        await Assert.That(CompletedIn(assignments)).Contains(member);
    }

    [Test]
    [Arguments($"h.name = {Query}.|")]
    [Arguments($"h.name = {Query} == |")]
    [Arguments($"h.name = {Query} in |")]
    [Arguments($"h.name = {Query} as |")]
    [Arguments($"h.name = {Query}.Contains(|)")]
    [Arguments($"h.name = {Query} in zone |")]
    [Arguments("h.name = (from p in |)")]
    public async Task A_completion_at_the_query_reads_no_type_of_it(string assignments)
    {
        await Assert.That(() => CompletedIn(assignments)).ThrowsNothing();
    }

    // A parameter may be called 'from', so only 'from x in' is a query there.
    [Test]
    [Arguments("(from ?? \"a\")")]
    [Arguments("(from is null ? \"a\" : \"b\")")]
    public async Task A_parameter_called_from_is_a_value(string value)
    {
        await Assert.That(ErrorsOf($"{Update}h.name = {value} }}", "from: String?")).IsEmpty();
    }

    private static IReadOnlyList<string> CompletedIn(string assignments) =>
        Asked.Labels($"{Schema}mutation m() {{ {Update}{assignments} }} }}");

    private static string[] ErrorsOf(string command, string parameters = "", bool isClosed = true)
    {
        var text = $"{Schema}mutation m({parameters}) {{ {command}{(isClosed ? " }" : "")}";

        return
        [
            .. ProjectCheck
                .Run([new ProjectFile("schema/app.goql", text)], Settings)
                .Diagnostics.Select(x =>
                    $"{x.Descriptor.Id} at '{text.Substring(x.Location!.TextSpan.Start, x.Location.TextSpan.Length)}'"
                ),
        ];
    }
}
