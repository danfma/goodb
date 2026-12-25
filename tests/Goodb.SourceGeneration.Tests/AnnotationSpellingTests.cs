using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The name of an annotation is glued to its <c>@</c>.</summary>
public sealed class AnnotationSpellingTests
{
    [Test]
    [Arguments("module d; entity E { @ primary id: Int; }")]
    [Arguments("module d; entity E { @\nprimary id: Int; }")]
    [Arguments("module d; @ entity E { @primary id: Int; }")]
    [Arguments("module d; @\nentity E { @primary id: Int; }")]
    [Arguments("module d; @ scalar N extending Int; entity E { @primary id: N; }")]
    [Arguments("@ module d; entity E { @primary id: Int; }")]
    [Arguments(
        "module d; entity E { @primary id: Int; } @ query q() { from e in E select e }"
    )]
    [Arguments(
        "module d; entity E { @primary id: Int; } group g { @ query q() { from e in E select e } }"
    )]
    public async Task The_name_of_an_annotation_is_glued_to_its_at(string schema)
    {
        var diagnostics = Filled.Diagnostics(schema);

        await Assert.That(diagnostics.Single()).Contains("right after '@'");
    }
}
