using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A value that meets a key is named in the message by the scalar that the user declared, and not by the type under it
/// (#240).
/// </summary>
public sealed class DeclaredTypeMessageTests
{
    private const string Schema = """
        module app

        scalar AccountCode extending String @csharp("Domain.AccountCode", converter: "Domain.AccountCodeConverter")
        scalar Branch extending Int
        alias Town = Branch
        alias Codes = List<AccountCode>

        session current: AccountCode
        session branch: Branch

        entity Account { id: Uuid @primary; code: AccountCode; branch: Branch; name: String }
        entity Entry { id: Uuid @primary; account: Account; code: AccountCode; branch: Branch; town: Town }

        """;

    [Test]
    [Arguments("query q(code: AccountCode) { # e.account == code # }", "AccountCode")]
    [Arguments("query q(code: AccountCode) { # code != e.account # }", "AccountCode")]
    [Arguments(
        "query q(code: AccountCode? = null) { # e.account == code when code # }",
        "AccountCode"
    )]
    [Arguments("query q(branch: Branch) { # e.account == branch # }", "Branch")]
    [Arguments("query q() { # e.account == session.current # }", "AccountCode")]
    [Arguments("query q() { # e.account == session.branch # }", "Branch")]
    [Arguments("query q() { # e.account == e.code # }", "AccountCode")]
    [Arguments("query q() { # e.account == e.branch # }", "Branch")]
    [Arguments("query q() { # e.account == e.town # }", "Town")]
    [Arguments("query q(code: String) { # e.account == code # }", "String")]
    [Arguments(
        "mutation m(id: Uuid) { with c = (update Account a where a.id == id set { a.branch = 1 } returning one a.code); delete Entry e where e.account == c }",
        "AccountCode"
    )]
    [Arguments(
        "mutation m(id: Uuid) { with c = (update Account a where a.id == id set { a.branch = 1 } returning one a.branch); delete Entry e where e.account == c }",
        "Branch"
    )]
    public async Task A_comparison_with_a_key_names_the_declared_type(string unit, string declared)
    {
        await Assert
            .That(Said(unit, "ORM634"))
            .Contains($"holds a key of 'Account' ('AccountKey'), not a plain '{declared}'; ");
    }

    [Test]
    [Arguments("code: AccountCode", "AccountCode")]
    [Arguments("code: AccountCode?", "AccountCode?")]
    [Arguments("code: Branch", "Branch")]
    [Arguments("code: String", "String")]
    public async Task An_assignment_to_a_reference_names_the_declared_type(
        string parameter,
        string declared
    )
    {
        var unit = $$"""
            mutation m({{parameter}}, id: Uuid) { update Entry e where e.id == id set { e.account = code } }
            """;

        await Assert
            .That(Said(unit, "ORM635"))
            .Contains(
                $"expects a key of type 'AccountKey', not plain '{declared}' parameter 'code'; "
            );
    }

    [Test]
    [Arguments("AccountCode", "AccountCode")]
    [Arguments("List<AccountCode>", "List<AccountCode>")]
    [Arguments("Codes", "List<AccountCode>")]
    public async Task A_parameter_of_another_type_than_its_member_is_named_as_it_is_declared(
        string type,
        string said
    )
    {
        var unit = $$"""
            mutation m(x: {{type}}, id: Uuid) { update Entry e where e.id == id set { e.branch = x } }
            """;

        await Assert.That(Said(unit, "ORM058")).Contains($"assigns the {said} parameter 'x' to ");
    }

    [Test]
    [Arguments("code", "AccountCode")]
    [Arguments("branch", "Branch")]
    [Arguments("name", "String")]
    public async Task A_binding_assigned_to_a_reference_names_the_declared_type(
        string member,
        string declared
    )
    {
        var unit = $$"""
            mutation m(id: Uuid) {
              with c = (update Account a where a.id == id set { a.branch = 1 } returning one a.{{member}})
              update Entry e where e.id == id set { e.account = c }
            }
            """;

        await Assert
            .That(Said(unit, "ORM635"))
            .Contains($"expects a key of type 'AccountKey', not plain '{declared}' binding 'c'; ");
    }

    private static string Said(string unit, string id)
    {
        var written = unit.Replace("{ # ", "{ from e in Entry where ", StringComparison.Ordinal)
            .Replace(" # }", " select { e.id } }", StringComparison.Ordinal);

        var diagnostics = GeneratorTestHarness
            .CreateUntrackedDriver(new TestAdditionalText("schema/app.goql", Schema + written))
            .RunGenerators(CSharpCompilation.Create("DeclaredTypes"))
            .GetRunResult()
            .Diagnostics;

        return string.Join(
            "\n",
            diagnostics.Select(x =>
                x.Id == id
                    ? x.GetMessage(CultureInfo.InvariantCulture)
                    : $"{x.Id} besides: {x.GetMessage(CultureInfo.InvariantCulture)}"
            )
        );
    }
}
