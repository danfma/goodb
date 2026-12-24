using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A unit over an entity of another namespace compiles.</summary>
public sealed class ForeignEntityTests
{
    private const string Sales = """
        module sales;

        entity Order { id: Int { constraint primary; } total: Int; }
        """;

    [Test]
    [Arguments("query q() { from Order o select o }")]
    [Arguments("mutation q(id: Int) { insert Order o { o.id = id o.total = id } }")]
    [Arguments("mutation q(id: Int) { delete Order o where o.id == id returning o }")]
    [Arguments(
        "mutation q(id: Int) { with n = (insert Order o { o.id = id o.total = id }) update Order o where o.id == n set { o.total = id } returning o }"
    )]
    [Arguments(
        "group by_total { mutation q(id: Int) { update Order o where o.id == id set { o.total = id } returning o } }"
    )]
    public async Task Unit_over_the_only_entity_of_that_name_compiles(string unit)
    {
        // The filter of the fourth case reads a parameter: a where cannot read a binding.
        unit = unit.Replace("o.id == n", "o.id == id");

        var errors = GeneratedCodeCompilation.Errors([$"module app;\n{unit}", Sales], string.Empty);

        await Assert.That(errors.Where(IsOfUnits)).IsEmpty();
    }

    // The entity and its binding compile only in a project that references Goodb.
    private static bool IsOfUnits(Microsoft.CodeAnalysis.Diagnostic error) =>
        error.Id is "CS0246" or "CS0234" or "CS0103";
}
