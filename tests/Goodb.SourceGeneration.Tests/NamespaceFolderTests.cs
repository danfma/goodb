using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The folders of a namespace are those of the file in its project. A file from outside has those of its
/// <c>Link</c>, and never those of the machine.
/// </summary>
public sealed class NamespaceFolderTests
{
    private const string Schema = "module app;\nentity A { id: Int @primary; }\n";

    [Test]
    [Arguments("/a/App/", "/a/App/schema/app.goql", "Root.Schema.App")]
    [Arguments("/a/App", "/a/App/schema/app.goql", "Root.Schema.App")]
    [Arguments("/a/App/", "/a/App/app.goql", "Root.App")]
    [Arguments("/a/App/", "/a/App/data/v.2/app.goql", "Root.Data.V._2.App")]
    [Arguments(@"C:\a\App\", @"C:\a\App\schema\app.goql", "Root.Schema.App")]
    [Arguments("/", "/schema/app.goql", "Root.Schema.App")]
    [Arguments("/a/App/", "schema/app.goql", "Root.Schema.App")]
    public async Task A_file_of_the_project_has_its_folders(
        string projectDir,
        string path,
        string expected
    )
    {
        await Assert.That(NamespacesOf(projectDir, (path, null))).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments("/a/AppShared/schema/app.goql")]
    [Arguments("/a/App.Tests/app.goql")]
    [Arguments("/a/app.goql")]
    [Arguments("/home/someone/common/schema/app.goql")]
    [Arguments("/a/App/../Common/app.goql")]
    [Arguments("../Common/app.goql")]
    public async Task A_file_from_outside_has_no_folder(string path)
    {
        await Assert.That(NamespacesOf("/a/App/", (path, null))).IsEquivalentTo(["Root.App"]);
    }

    [Test]
    [Arguments("Shared/Data/app.goql", "Root.Shared.Data.App")]
    [Arguments(@"Shared\Data\app.goql", "Root.Shared.Data.App")]
    [Arguments("app.goql", "Root.App")]
    [Arguments("", "Root.App")]
    [Arguments("../Common/app.goql", "Root.App")]
    [Arguments("/home/someone/app.goql", "Root.App")]
    [Arguments(@"C:\someone\app.goql", "Root.App")]
    public async Task A_file_from_outside_has_the_folders_of_its_link(string link, string expected)
    {
        var namespaces = NamespacesOf("/a/App/", ("/a/Common/app.goql", link));

        await Assert.That(namespaces).IsEquivalentTo([expected]);
    }

    // The .NET SDK always says where the project is; without it a full path does not tell which folders are its own.
    [Test]
    [Arguments(null, "Root.App")]
    [Arguments("Shared/app.goql", "Root.Shared.App")]
    public async Task A_full_path_without_a_project_folder_gives_no_folder_of_the_machine(
        string? link,
        string expected
    )
    {
        var namespaces = NamespacesOf(string.Empty, ("/home/someone/app.goql", link));

        await Assert.That(namespaces).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task A_link_does_not_move_a_file_of_the_project()
    {
        var namespaces = NamespacesOf("/a/App/", ("/a/App/schema/app.goql", "Elsewhere/app.goql"));

        await Assert.That(namespaces).IsEquivalentTo(["Root.Schema.App"]);
    }

    [Test]
    public async Task A_unit_of_the_project_finds_the_entity_of_a_linked_file()
    {
        var result = Run(
            "/a/App/",
            ("/a/Common/model.goql", "Shared/model.goql", Schema),
            (
                "/a/App/units/q.goql",
                null,
                "module app;\nquery q() { from a in A select a }\n"
                    + "mutation d(k: Int) { delete A a where a.id == k }\n"
                    + "group g { query r() { from a in A select a } }"
            )
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var sources = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(sources).Contains("global::Root.Shared.App.A");
        await Assert.That(sources).Contains("namespace Root.Units.App");
    }

    private static string[] NamespacesOf(string projectDir, (string Path, string? Link) file) =>
        [
            .. Run(projectDir, (file.Path, file.Link, Schema))
                .GeneratedTrees.Where(x =>
                    !x.FilePath.EndsWith("__GoodbSchemaSnapshot.g.cs", StringComparison.Ordinal)
                )
                .Select(x => x.ToString())
                .SelectMany(x => x.Split('\n'))
                .Where(x => x.StartsWith("namespace ", StringComparison.Ordinal))
                .Select(x => x["namespace ".Length..].TrimEnd(';', '\r', ' '))
                .Distinct(),
        ];

    private static GeneratorDriverRunResult Run(
        string projectDir,
        params (string Path, string? Link, string Text)[] files
    )
    {
        var metadata = files
            .Where(x => x.Link is not null)
            .ToDictionary(
                x => x.Path,
                x => new Dictionary<string, string>
                {
                    ["build_metadata.AdditionalFiles.Link"] = x.Link!,
                }
            );

        var options = new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = "Root",
            ["build_property.ProjectDir"] = projectDir,
        };

        return GeneratorTestHarness
            .CreateDriver(
                new TestOptionsProvider(options, metadata),
                [.. files.Select(x => new TestAdditionalText(x.Path, x.Text))]
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
