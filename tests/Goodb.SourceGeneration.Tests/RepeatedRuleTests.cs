using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>#473: a rule that repeats another one of its entity is <c>ORM107</c>, at the second of the two.</summary>
public sealed class RepeatedRuleTests
{
    [Test]
    [Arguments("unique(shop, code)")]
    [Arguments("unique(code, distinct_nulls: false)")]
    [Arguments("unique(shop, where: open)")]
    [Arguments("index(shop, code desc)")]
    [Arguments("index(shop, where: open && shop > 1)")]
    [Arguments("postgres::index(shop, include: (code))")]
    [Arguments("check(shop > id)")]
    public async Task The_second_of_two_is_refused_and_names_the_first(string rule)
    {
        var schema = Item($"{rule}\n{rule}");

        var found = GeneratedOutput
            .Run(schema)
            .Diagnostics.Single(x => x.Severity == DiagnosticSeverity.Error);

        await Assert.That(found.Id).IsEqualTo("ORM107");
        await Assert.That(found.Severity).IsEqualTo(DiagnosticSeverity.Error);

        await Assert
            .That(found.Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(schema.Split('\n').ToList().LastIndexOf(rule));

        await Assert
            .That(found.GetMessage(null))
            .Contains($"schema/app.goql({schema.Split('\n').ToList().IndexOf(rule) + 1})");
    }

    [Test]
    [Arguments("code: String? @index @index", "'@index'")]
    [Arguments("code: String? @check(code != \"\") @check(code != \"\")", "'@check'")]
    public async Task One_of_a_member_counts(string member, string said)
    {
        var schema = Item("check(shop > id)")
            .Replace("code: String?", member, System.StringComparison.Ordinal);

        var found = GeneratedOutput.Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM107");
        await Assert.That(found.GetMessage(null)).StartsWith(said);
    }

    [Test]
    // Two names are two on purpose, and one name is none that was given.
    [Arguments("unique(shop, code); unique(shop, code, name: \"other\")")]
    [Arguments("index(shop); index(shop, name: \"other\")")]
    [Arguments("index(shop, name: \"one\"); index(shop, name: \"other\")")]
    [Arguments("check(shop > 1); check(shop > 1, name: \"other\")")]
    [Arguments("unique(shop, code); unique(code, shop)")]
    [Arguments("index(shop); index(shop desc, code)")]
    [Arguments("unique(shop, code); index(shop, code)")]
    [Arguments("unique(shop, code); unique(shop, code, across_tenants: true)")]
    [Arguments("check(shop > 1, name: \"one\"); check(shop < 9, name: \"other\")")]
    public async Task Two_that_differ_are_left(string rules) =>
        await Assert
            .That(GeneratedOutput.Ids(GeneratedOutput.Run(Item(rules))))
            .DoesNotContain("ORM107");

    // The entity, and not what it inherits, is where the one too many stands, and each entity that inherits a pair finds it.
    [Test]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    public async Task One_that_is_inherited_counts_and_a_pair_is_told_once(string kind)
    {
        const string members = "{ shop: Int; code: String?; rules { unique(shop, code) } }";

        var repeats =
            $"module app\n{kind} Coded {members}\n"
            + "entity A extending Coded { id: Int @primary; rules { unique(shop, code) } }";

        var inherits =
            $"module app\n{kind} Coded {members.Replace("rules {", "rules { unique(shop, code);", System.StringComparison.Ordinal)}\n"
            + "entity A extending Coded { id: Int @primary }\nentity B extending Coded { id: Int @primary }";

        var found = GeneratedOutput.Run(repeats).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM107");
        await Assert.That(found.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);

        await Assert
            .That(GeneratedOutput.Ids(GeneratedOutput.Run(inherits)))
            .IsEquivalentTo(["ORM107"]);
    }

    [Test]
    public async Task An_inherited_unique_member_repeated_in_rules_is_refused()
    {
        const string schema =
            "module app\n"
            + "trait Coded { code: String @unique }\n"
            + "entity A extending Coded { id: Int @primary; rules { unique(code) } }";

        var found = GeneratedOutput.Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM107");
        await Assert.That(found.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
        await Assert.That(found.GetMessage(null)).Contains("schema/app.goql(2)");
    }

    private static string Item(string rules) =>
        "module app\nentity Item {\nid: Int @primary\nshop: Int\ncode: String?\nopen: Bool\nrules {\n"
        + $"{rules}\n}}\n}}";
}
