using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A part of a namespace that is a C# keyword is written escaped.</summary>
public sealed class KeywordNamespaceTests
{
    private const string Schema =
        "module app;\nentity A { id: Int @primary; }\nquery q() { from a in A select a }\n"
        + "mutation d(k: Int) { delete A a where a.id == k }\n"
        + "group g { query r() { from a in A select a } }";

    [Test]
    [Arguments("a.class", "A.@class.App")]
    [Arguments("a.new/b.int", "A.@new.B.@int.App")]
    [Arguments("a.var", "A.var.App")]
    public async Task A_folder_with_a_keyword_gives_a_namespace_that_compiles(
        string folder,
        string expected
    )
    {
        // The user code compiles only if the namespace is the expected one.
        var errors = GeneratedCodeCompilation.Errors(
            [Schema],
            $"class Use {{ {expected}.A? Entity; }}",
            folder
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // The entity of another namespace is written by its whole name.
    [Test]
    public async Task A_unit_reaches_an_entity_of_a_namespace_with_a_keyword()
    {
        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText(
                    "a.class/model.goql",
                    "module app;\nentity A { id: Int @primary; }"
                ),
                new TestAdditionalText(
                    "units/q.goql",
                    "module app;\nquery q() { from a in A select a }"
                ),
            ],
            "class Use { A.@class.App.A? Entity; }"
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }
}
