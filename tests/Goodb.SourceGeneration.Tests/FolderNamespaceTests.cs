using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Folders that are no C# identifiers still give a namespace that compiles.</summary>
public sealed class FolderNamespaceTests
{
    [Test]
    [Arguments("my folder (x)", "MyFolder_x_.App")]
    [Arguments("1st", "_1st.App")]
    [Arguments("a+b@c", "A_b_c.App")]
    [Arguments("v1.0", "V1._0.App")]
    [Arguments("_/q", "Q.App")]
    [Arguments("café/Überblick", "Café.Überblick.App")]
    [Arguments("a.b", "A.b.App")]
    public async Task A_folder_gives_a_namespace_that_compiles(string folder, string expected)
    {
        // The user code compiles only if the namespace is the expected one.
        var errors = GeneratedCodeCompilation.Errors(
            ["module app;\nentity A { @primary id: Int; }\nquery q() { from a in A select a }"],
            $"class Use {{ {expected}.A? Entity; }}",
            folder
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }
}
