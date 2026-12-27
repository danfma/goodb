using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The <c>select</c> of a query gives the row or a record, so a member alone is told how it is written.</summary>
public sealed class SelectedMemberFormTests
{
    private const string Schema = """
        module app;

        entity Team { id: Int @primary; name: String; }
        entity User { id: Int @primary; email: String; team: Team; }
        """;

    [Test]
    [Arguments("select u.email", "select { u.email }")]
    [Arguments("select distinct u.email", "select distinct { u.email }")]
    [Arguments("select u.team.name", "select { u.team.name }")]
    [Arguments("join t in Team on t.id == u.id select t.name", "select { t.name }")]
    [Arguments("left join t in Team on t.id == u.id select t?.name", "select { t?.name }")]
    [Arguments("select u.email.Length + 1", "select { name = … }")]
    [Arguments("select u.email.ToLower()", "select { name = … }")]
    public async Task A_member_alone_is_told_what_to_write(string rest, string written)
    {
        var messages = Messages($"query q() {{ from u in User {rest} }}");

        await Assert.That(messages).Count().IsEqualTo(1);

        await Assert
            .That(messages[0])
            .IsEqualTo(
                $"ORM001 GoodbQL syntax error: a query selects the row or a record, not a value alone; write '{written}'"
            );
    }

    [Test]
    [Arguments("select { u.email }")]
    [Arguments("select distinct { u.email }")]
    [Arguments("join t in Team on t.id == u.id select { t.name }")]
    public async Task What_the_message_says_to_write_is_accepted(string rest)
    {
        await Assert.That(Messages($"query q() {{ from u in User {rest} }}")).IsEmpty();
    }

    // The form that was removed is still told apart.
    [Test]
    public async Task A_member_with_no_alias_before_its_dot_is_the_removed_form()
    {
        var messages = Messages("query q() { from u in User where .id == 1 select u }");

        await Assert.That(messages[0]).StartsWith("ORM020 ");
    }

    private static string[] Messages(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];
}
