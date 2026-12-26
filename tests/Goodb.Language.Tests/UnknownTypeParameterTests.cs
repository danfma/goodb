using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// A generator says nothing of the rules of a unit in a file that does not parse; who reads the library is told.
public sealed class UnknownTypeParameterTests
{
    private const string Schema = "module app; entity User { id: Int @primary; name: String; } ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("query q(a: optional Nope) { from u in User where u.name == a select u }")]
    [Arguments("query q(a: optional Nope) { from u in User order by u.id take a select u }")]
    public async Task An_optional_one_that_no_when_names_is_told(string unit)
    {
        var told = RulesOf(unit);

        await Assert.That(told).IsEquivalentTo(["ORM001", "ORM061"]);
    }

    [Test]
    [Arguments("query q(a: optional Nope) { from u in User where u.name == a when a select u }")]
    [Arguments("query q(a: Nope) { from u in User where u.name == a select u }")]
    [Arguments("query q(a: List<Nope>) { from u in User where u.name in a select u }")]
    [Arguments("query q(name: Nope) { from u in User where u.name == name select u }")]
    [Arguments("mutation m(a: Nope) { update User u where u.id == 1 set { u.name = a } }")]
    [Arguments("mutation m(a: Nope) { delete User u where u.id == a + 1 }")]
    public async Task Nothing_is_said_of_its_uses(string unit)
    {
        var told = RulesOf(unit);

        await Assert.That(told).IsEquivalentTo(["ORM001"]);
    }

    private static IReadOnlyList<string> RulesOf(string unit) =>
        [
            .. ProjectCheck
                .Run([new ProjectFile("schema/app.goql", Schema + unit)], Settings)
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
