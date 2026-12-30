using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

/// <summary>What an editor says of <c>pick n per key</c>, whole and while it is still being written (094).</summary>
public sealed class PickEditorTests
{
    private const string Schema =
        "module app; entity Price { id: Int @primary; kind: String; since: Int } ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("pick 1 per p.kind", "ORM667")]
    [Arguments("order by p.since pick 1 per p.kind", "")]
    public async Task The_editor_says_what_the_build_does(string clauses, string id)
    {
        await Assert.That(Ids($"query q() {{ from p in Price {clauses} select p }}")).IsEqualTo(id);
    }

    // The error is that the clause is not whole, and nothing that only follows from it.
    [Test]
    [Arguments("order by p.since pick")]
    [Arguments("order by p.since pick 1")]
    [Arguments("order by p.since pick 1 per")]
    [Arguments("order by p.since pick 1 per p.kind,")]
    [Arguments("pick 1 per")]
    public async Task A_clause_cut_short_says_one_thing(string clauses)
    {
        var said = Ids($"query q() {{ from p in Price {clauses}");

        await Assert.That(said).IsEqualTo("ORM001").Or.IsEqualTo("ORM679");
    }

    private static string Ids(string unit) =>
        string.Join(
            " ",
            ProjectCheck
                .Run([new ProjectFile("/sample/a.goql", Schema + unit)], Settings)
                .Diagnostics.Select(x => x.Descriptor.Id)
        );
}
