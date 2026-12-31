using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

/// <summary>What an editor says and offers of filters that are left out, whole and half written (102).</summary>
public sealed class OrWhereEditorTests
{
    private const string Schema =
        "module app; entity Price { id: Int @primary; kind: String; since: Int } ";

    private const string Query = "query q(a: String? = null, b: Int? = null) { from p in Price ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("where p.kind == a when a or where p.since == b when b select p }", "")]
    [Arguments("where p.id == 1 or where p.since == 2 select p }", "ORM698")]
    [Arguments(
        "where any(from x in Price where x.since == p.since where x.kind == a when a) select p }",
        ""
    )]
    [Arguments(
        "where any(from x in Price where x.id == p.id or where x.since == p.since) select p }",
        "ORM698"
    )]
    public async Task The_editor_says_what_the_build_does(string clauses, string id)
    {
        await Assert.That(Ids(clauses)).IsEqualTo(id);
    }

    // What is missing may be the 'when' that makes the clause right.
    [Test]
    [Arguments("where p.id == 1 or")]
    [Arguments("where p.id == 1 or where")]
    [Arguments("where p.id == 1 or where p.since == 2")]
    [Arguments("where p.id == 1 or where p.since == b")]
    [Arguments("where p.id == 1 or where p.since == b when")]
    [Arguments("where p.id == 1 or where p.since == b when b")]
    [Arguments("where any(from x in Price where x.kind == a")]
    [Arguments("where any(from x in Price where x.kind == a when")]
    [Arguments("where any(from x in Price where x.id == 1 or where x.kind == a")]
    public async Task A_filter_cut_short_says_that_alone(string clauses)
    {
        await Assert.That(Ids(clauses)).IsEqualTo("ORM001");
    }

    [Test]
    [Arguments("where p.kind == a when a |")]
    [Arguments("where p.id == 1 |")]
    [Arguments("where p.kind == a when a or where p.id == 1 |")]
    [Arguments("where any(from x in Price where x.kind == a when a |) select p }")]
    public async Task Another_filter_is_offered_after_one(string clauses)
    {
        await Assert.That(Asked.Labels(Schema + Query + clauses)).Contains("or where");
    }

    [Test]
    [Arguments("|")]
    [Arguments("where p.id == 1 order by p.id |")]
    public async Task It_is_offered_after_a_filter_alone(string clauses)
    {
        await Assert.That(Asked.Labels(Schema + Query + clauses)).DoesNotContain("or where");
    }

    [Test]
    public async Task A_mutation_is_offered_none()
    {
        var labels = Asked.Labels(
            Schema + "mutation m(id: Int) { delete Price p where p.id == id | }"
        );

        await Assert.That(labels).DoesNotContain("or where");
    }

    [Test]
    public async Task When_and_its_parameters_are_offered_inside_parentheses()
    {
        const string Start = "where any(from x in Price where x.kind == a ";

        await Assert.That(Asked.Labels(Schema + Query + Start + "|) select p }")).Contains("when");
        await Assert
            .That(Asked.Labels(Schema + Query + Start + "when |) select p }"))
            .Contains("a");
    }

    private static string Ids(string clauses) =>
        string.Join(
            " ",
            ProjectCheck
                .Run([new ProjectFile("/sample/a.goql", Schema + Query + clauses)], Settings)
                .Diagnostics.Select(x => x.Descriptor.Id)
        );
}
