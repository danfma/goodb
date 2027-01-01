using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The signature of a mutation with <c>returning</c>, by whether it can find no row.</summary>
public sealed class ReturningNoRowTests
{
    private const string Schema = """
        module shop

        entity Item { id: Int @primary; name: String; note: String?; at: LocalDateTime }
        """;

    private const string Insert =
        "insert Item i { i.id = id; i.name = name; i.at = \"2024-01-31T10:00:00\" }";

    [Test]
    [Arguments("update Item i where i.id == id set { i.name = name }")]
    [Arguments("delete Item i where i.id == id")]
    public async Task An_update_or_a_delete_returns_a_value_that_may_be_missing(string write)
    {
        var source = $$"""
            mutation whole(id: Int, name: String) { {{write}} returning one i }
            mutation key(id: Int, name: String) { {{write}} returning one i.id }
            mutation text(id: Int, name: String) { {{write}} returning one i.name }
            mutation moment(id: Int, name: String) { {{write}} returning one i.at }
            mutation part(id: Int, name: String) { {{write}} returning one { i.id; i.note } }
            group items { mutation one(id: Int, name: String) { {{write}} returning one i.id } }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("ValueTask<Item?> Whole(");
        await Assert.That(generated).Contains("ValueTask<int?> Key(");
        await Assert.That(generated).Contains("ValueTask<string?> Text(");
        await Assert.That(generated).Contains("ValueTask<global::System.DateTime?> Moment(");
        await Assert.That(generated).Contains("ValueTask<PartResult?> Part(");
        await Assert.That(generated).Contains("ValueTask<int?> One(");
        await Assert.That(generated).Contains("QuerySingleOrDefaultAsync");
        await Assert.That(generated).DoesNotContain("ExecuteCommandAsync");

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    [Test]
    public async Task An_insert_and_an_upsert_with_update_always_return_a_row()
    {
        var source = $$"""
            mutation plain(id: Int, name: String) { {{Insert}} returning i.id }
            mutation upsert(id: Int, name: String) { insert Item i matched by i.id { i.id = id; i.name = name; i.at = "2024-01-31T10:00:00" } else update { i.name = name } returning i.note }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("ValueTask<int> Plain(");
        await Assert.That(generated).Contains("ValueTask<string?> Upsert(");
        await Assert.That(generated).DoesNotContain("QuerySingleOrDefaultAsync");
    }

    [Test]
    [Arguments(
        "mutation m(id: Int) { update Item i where i.id == id set { i.name = \"x\" } returning one i.note }"
    )]
    [Arguments("mutation m(id: Int) { delete Item i where i.id == id returning one i.note }")]
    [Arguments(
        "group g { mutation m(id: Int) { delete Item i where i.id == id returning one i.note } }"
    )]
    [Arguments(
        "mutation m(id: Int) { with a = (delete Item i where i.id == id returning one i.id); delete Item i where i.id == a returning one i.note }"
    )]
    public async Task One_optional_member_cannot_say_whether_there_was_a_row(string unit)
    {
        var diagnostics = Driver(unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM150"]);

        await Assert
            .That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains("returning one { i.note }");
    }

    [Test]
    public async Task A_binding_may_hold_one_optional_member()
    {
        var diagnostics = Driver(
            "mutation m(id: Int) { atomic { with a = (delete Item i where i.id == id returning one i.note); update Item i where i.id == id set { i.note = a } } }"
        ).Diagnostics;

        await Assert.That(diagnostics).IsEmpty();
    }

    private static string Generated(string unit) =>
        string.Join(
            "\n",
            Driver(unit)
                .GeneratedTrees.Where(x =>
                    !x.FilePath.EndsWith(".Binding.g.cs", System.StringComparison.Ordinal)
                )
                .Select(x => x.ToString())
        );

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Driver(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{Schema}\n{unit}"))
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Test"))
            .GetRunResult();
}
