using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// 045: a reference compared with a key, beside column types (044), policies (041) and items of maps (047).
/// </summary>
public sealed class TypedKeyFeatureTests
{
    private const string Schema = """
        module app;

        scalar UserId extending Long @csharp("Domain.UserId", converter: "App.UserIdConverter");
        scalar AccountId extending Uuid @postgres::column_type("varchar(36)") @csharp("Domain.AccountId", converter: "App.AccountIdConverter");
        scalar Title extending String;

        session viewer: UserId;

        entity User { id: UserId @primary @generated; name: String; }
        entity Account { id: AccountId @primary; }

        entity Folder {
          id: Long @primary;
          owner: User;
          account: Account;
          documents: Map<String, Document>(key: title);
        }

        entity Document { id: Long @primary; folder: Folder; owner: User; title: String; rules { unique(folder, title); } }
        """;

    [Test]
    public async Task The_value_is_cast_to_the_type_of_the_column_and_converted_once()
    {
        var source = Source(
            "query q(account: AccountId) { from f in Folder where f.account == account select f }"
        );

        await Assert.That(source).Contains("\"account_id\" = $1::varchar(36)");
        await Assert.That(Count(source, "AccountIdConverter.ToDatabase(")).IsEqualTo(1);
    }

    // The item is named by a 'let', which is a row that its reference is compared from.
    [Test]
    [Arguments("d?.owner == owner")]
    [Arguments("owner != d?.owner")]
    public async Task The_reference_of_an_item_that_is_named_is_compared(string condition)
    {
        var source = Source(
            "query q(t: Title, owner: UserId) { from f in Folder let d = f.documents[t] "
                + $"where {condition} select f }}"
        );

        await Assert.That(source).Contains("\"f.documents\".\"owner_id\"");
        await Assert.That(source).DoesNotContain("\"app\".\"user\"");
        await Assert.That(Count(source, "UserIdConverter.ToDatabase(")).IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "query q(owner: UserId) { from f in Folder where any(from d in f.documents where d.owner == owner) select f }"
    )]
    [Arguments(
        "query q(owner: UserId) { from f in Folder join d in Document on d.folder.id == f.id && d.owner == owner select f }"
    )]
    [Arguments(
        "query q(owner: UserId) { from f in Folder left join d in Document on d.owner == owner select { id = f.id, title = d?.title } }"
    )]
    public async Task The_reference_of_a_joined_row_is_compared(string unit)
    {
        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert.That(Source(unit)).Contains("\"d\".\"owner_id\" = $1");
    }

    // An item is read through its members, as with a key of several columns, and a session value is no value of a
    // caller: a policy compares it with a reference, and a unit names the member.
    [Test]
    [Arguments(
        "query q(t: Title, owner: UserId) { from f in Folder where f.documents[t]?.owner == owner select f }"
    )]
    [Arguments("query q() { from f in Folder where f.owner == session::viewer select f }")]
    public async Task Anything_else_still_asks_for_a_member(string unit)
    {
        await Assert.That(Diagnostics(unit).SequenceEqual(["ORM065"])).IsTrue();
    }

    private static int Count(string source, string text) => source.Split(text).Length - 1;

    // The file of the queries alone: the bindings of the entities convert and select too.
    private static string Source(string unit) =>
        Run(unit)
            .GeneratedTrees.Single(x =>
                x.FilePath.Contains("Queries.", System.StringComparison.Ordinal)
            )
            .ToString();

    private static GeneratorDriverRunResult Run(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static string[] Diagnostics(string unit) =>
        [.. Run(unit).Diagnostics.Select(x => x.Id)];
}
