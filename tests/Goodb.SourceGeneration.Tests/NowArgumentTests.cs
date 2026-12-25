using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>std::now()</c> is an argument of <c>@default</c> alone.</summary>
public sealed class NowArgumentTests
{
    private const string Id = "@primary id: Int;";

    [Test]
    [Arguments("@min(std::now()) at: DateTime;")]
    [Arguments("@max(std::now()) at: DateTime;")]
    [Arguments("@one_of(std::now()) at: DateTime;")]
    [Arguments("@range(\"2024-01-01T00:00:00Z\", std::now()) at: DateTime;")]
    [Arguments("@column(std::now()) at: DateTime;")]
    public async Task Now_belongs_to_default_alone(string member)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM109 ");
        await Assert.That(diagnostics.Single()).Contains("std::now() belongs to '@default' alone");
    }
}
