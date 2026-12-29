using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>035: what extends a refused <c>trait</c> lacks its members, and says nothing more.</summary>
public sealed class RefusedTraitTests
{
    private const string Holder = "entity Audited { id: Uuid @primary; }";
    private const string Trait = "trait Audited { at: DateTime; }";
    private const string Extender = "entity E extending Audited { id: Uuid @primary; }";
    private const string Unit = "query q() { from e in E select { at = e.at } }";

    [Test]
    [Arguments(Holder, Trait + " " + Extender)]
    [Arguments(Holder, Trait + " " + Extender + " " + Unit)]
    public async Task What_extends_a_trait_whose_name_another_file_holds_says_nothing_more(
        string holding,
        string extending
    )
    {
        var result = GeneratedOutput.Run(
            ("schema/a.goql", $"module app; {holding}"),
            ("schema/b.goql", $"module app; {extending}")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    [Arguments(Holder + " " + Trait + " " + Extender + " " + Unit)]
    [Arguments(Trait + " " + Holder + " " + Extender + " " + Unit)]
    [Arguments(Trait + " " + Extender + " " + Holder + " " + Unit)]
    [Arguments("scalar Audited extending Int; " + Trait + " " + Extender + " " + Unit)]
    [Arguments(Trait + " " + Extender + " scalar Audited extending Int; " + Unit)]
    [Arguments("trait Int { at: DateTime; } entity E extending Int { id: Uuid @primary; } " + Unit)]
    [Arguments("trait Audited { x: Int; } " + Trait + " " + Extender + " " + Unit)]
    [Arguments(
        Holder
            + " "
            + Trait
            + " trait Stamped extending Audited { } entity E extending Stamped { id: Uuid @primary; rules { unique(at); } } "
            + Unit
    )]
    public async Task What_extends_a_refused_trait_says_nothing_more(string schema)
    {
        var result = GeneratedOutput.Run($"module app; {schema}");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    [Arguments("trait Audited { at: DateTime { constraint unique; } }")]
    [Arguments("trait Audited { at: DateTime; constraint unique on (at); }")]
    public async Task The_removed_forms_of_a_refused_trait_are_still_told(string trait)
    {
        var result = GeneratedOutput.Run(
            ("schema/a.goql", $"module app; {Holder}"),
            ("schema/b.goql", $"module app; {trait} {Extender}")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM105", "ORM323"]);
    }

    [Test]
    public async Task What_extends_the_entity_from_a_file_without_the_trait_is_judged_as_ever()
    {
        var result = GeneratedOutput.Run(
            ("schema/a.goql", $"module app; {Holder} entity F extending Audited {{ x: Nope; }}"),
            ("schema/b.goql", $"module app; {Trait}")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM002", "ORM323"]);
    }
}
