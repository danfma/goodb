using System;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The schema and the units of a file are read apart; what the text itself has wrong is told once.</summary>
public sealed class LexicalProblemTests
{
    private const string Id = "@primary id: Int;";

    [Test]
    [Arguments("module d; entity E { @primary id: Int; } /* open")]
    [Arguments("module d; entity E { @primary id: Int; @max(5.) n: Int; }")]
    [Arguments(
        "module d; entity E { @primary id: Int; } query q() { from e in E where e.id > 5. select e }"
    )]
    public async Task The_generator_tells_it_once(string text)
    {
        var diagnostics = Filled.Diagnostics(text);

        await Assert.That(diagnostics.Single()).StartsWith("ORM001 ");
    }

    // A number that is wrong in a unit leaves the entities of the file to be generated.
    [Test]
    public async Task The_entities_of_a_file_with_a_malformed_number_are_generated()
    {
        var generated = Filled.Generated(
            $"module d; entity E {{ {Id} }}",
            "query q() { from e in E where e.id > 5. select e }"
        );

        await Assert.That(generated).Contains("class E");
    }
}
