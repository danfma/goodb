using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A write whose statement a database would refuse is a build error.</summary>
public sealed class WriteCompletenessTests
{
    private const string Schema = """
        module app

        abstract entity Versioned { version: Int @concurrency }

        entity Owner { id: Int @primary }

        entity T extending Versioned {
          id: Int @primary
          name: String
          note: String?
          owner: Owner
          editor: Owner?
        }
        """;

    [Test]
    [Arguments(
        "update T t where t.id == id set { t.name = \"x\"; t.name = \"y\" }",
        "ORM028",
        "'name'"
    )]
    [Arguments("update T t where t.id == id set { }", "ORM059", "'set'")]
    [Arguments("insert T t { }", "ORM059", "'insert'")]
    [Arguments("insert T t { t.id = id; t.owner.id = id }", "ORM026", "'name'")]
    [Arguments("insert T t { t.id = id; t.name = \"a\" }", "ORM026", "'owner'")]
    [Arguments("insert T t { t.name = \"a\"; t.owner.id = id }", "ORM026", "'id'")]
    [Arguments(
        "insert T t { t.id = id; t.id = id; t.name = \"a\"; t.owner.id = id }",
        "ORM028",
        "'id'"
    )]
    [Arguments(
        "insert T t { t.id = id; t.id = id; t.name = \"a\"; t.owner.id = id }",
        "ORM028",
        "'id'"
    )]
    [Arguments(
        "update T t where t.id == id set { t.owner.id = id; t.owner.id = id }",
        "ORM028",
        "'owner.id'"
    )]
    [Arguments("update T t where t.id == id set { t.name = std::nope() }", "ORM065", "std::nope")]
    [Arguments(
        "with n = (insert Owner o { } returning o.id); delete T t where t.id == id",
        "ORM059",
        "'insert'"
    )]
    public async Task Incomplete_or_repeated_write_is_refused(string body, string id, string named)
    {
        var diagnostics = Diagnostics($"mutation m(id: Int) {{ {body} }}");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);

        await Assert.That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture)).Contains(named);
    }

    [Test]
    public async Task Insert_may_leave_out_optional_members_and_the_concurrency_token()
    {
        var diagnostics = Diagnostics(
            "mutation m(id: Int) { insert T t { t.id = id; t.name = \"a\"; t.owner.id = id } }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{unit}"))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics,
        ];
}
