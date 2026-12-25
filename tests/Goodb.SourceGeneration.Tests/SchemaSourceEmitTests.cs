using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The snapshot carries the text of the schema files (specs/031, piece E), read from the compiled code.</summary>
public sealed class SchemaSourceEmitTests
{
    private const string Schema =
        "module app;\nentity User { @primary id: Uuid; email: String; }\n";

    private static readonly string[] Both = ["schema/b.goql", "schema/odd.goql"];

    [Test]
    public async Task The_snapshot_gives_back_the_text_of_each_file_whatever_it_holds()
    {
        // Quotes that would end a raw string, escapes, both line ends and a surrogate without its pair.
        var odd =
            "module app;\r\n# \"\"\" \\\" \\n {0} \uD800 \uDFFF 😀 \u2028 \u0085 \0 é\n"
            + "entity User { @primary id: Uuid; }\n\"\"\"";

        var units = "module app;\nquery all_users() { from u in User select u }\n";

        var sources = SourcesOf(
            new Dictionary<string, string>(),
            new TestAdditionalText("schema/odd.goql", odd),
            new TestAdditionalText("schema/b.goql", units)
        );

        await Assert.That(sources.Select(x => x.Path)).IsEquivalentTo(Both);
        await Assert.That(sources[0].Text == units).IsTrue();
        await Assert.That(sources[1].Text == odd).IsTrue();

        await Assert
            .That(sources.Select(x => x.NamingConvention).Distinct().Single())
            .IsEqualTo("snake_case");
    }

    [Test]
    public async Task The_convention_of_the_project_goes_with_each_file()
    {
        var sources = SourcesOf(
            new Dictionary<string, string>
            {
                ["build_property.GoodbNamingConvention"] = "Verbatim",
            },
            new TestAdditionalText("schema/app.goql", Schema)
        );

        await Assert.That(sources.Single().NamingConvention).IsEqualTo("verbatim");
    }

    // Nothing of the machine goes into the assembly.
    [Test]
    [Arguments("/home/ana/App/schema/app.goql", "", "schema/app.goql")]
    [Arguments("/home/ana/App/app.goql", "", "app.goql")]
    [Arguments("/home/ana/App/schema/../model/app.goql", "", "model/app.goql")]
    [Arguments("/home/ana/common/billing.goql", "", "billing.goql")]
    [Arguments("/home/ana/AppShared/billing.goql", "", "billing.goql")]
    [Arguments("/home/ana/common/billing.goql", "Shared/billing.goql", "Shared/billing.goql")]
    [Arguments("/home/ana/common/billing.goql", "Shared\\billing.goql", "Shared/billing.goql")]
    [Arguments("/home/ana/common/billing.goql", "/home/ana/billing.goql", "billing.goql")]
    [Arguments("/home/ana/common/billing.goql", "../billing.goql", "billing.goql")]
    [Arguments("../common/billing.goql", "", "billing.goql")]
    public async Task The_path_of_a_file_is_that_in_the_project(
        string path,
        string link,
        string expected
    )
    {
        var options = new TestOptionsProvider(
            new() { ["build_property.ProjectDir"] = "/home/ana/App/" },
            new() { [path] = new() { ["build_metadata.AdditionalFiles.Link"] = link } }
        );

        var sources = SourcesOf(options, new TestAdditionalText(path, Schema));

        await Assert.That(sources.Single().Path).IsEqualTo(expected);
    }

    // As the tests of the folders do without a project folder: a rooted path says nothing of the project.
    [Test]
    [Arguments("/home/ana/App/schema/app.goql")]
    [Arguments("C:\\Users\\ana\\App\\schema\\app.goql")]
    public async Task A_rooted_path_without_a_project_folder_is_left_out(string path)
    {
        var sources = SourcesOf(
            new Dictionary<string, string>(),
            new TestAdditionalText(path, Schema)
        );

        await Assert.That(sources.Single().Path).IsEqualTo("app.goql");
    }

    // So that what was kept can be compared with a schema that has no table left.
    [Test]
    public async Task A_project_without_a_table_registers_a_snapshot()
    {
        var snapshot = SnapshotOf(
            new TestOptionsProvider([]),
            new TestAdditionalText(
                "schema/app.goql",
                "module app;\nabstract entity Audited { created_at: DateTime; }\n"
            )
        );

        await Assert.That(snapshot.Tables).IsEmpty();
        await Assert.That(snapshot.Schemas).IsEmpty();
        await Assert.That(snapshot.Sources.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_project_without_schema_files_registers_none()
    {
        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("migrations/0001_a.goqm", "keep entity A;"))
            .RunGenerators(CSharpCompilation.Create("Tests"));

        await Assert.That(driver.GetRunResult().Results[0].GeneratedSources).IsEmpty();
    }

    private static IReadOnlyList<SchemaSource> SourcesOf(
        Dictionary<string, string> global,
        params AdditionalText[] files
    ) => SnapshotOf(new TestOptionsProvider(global), files).Sources;

    private static IReadOnlyList<SchemaSource> SourcesOf(
        TestOptionsProvider options,
        params AdditionalText[] files
    ) => SnapshotOf(options, files).Sources;

    // Compiles the snapshot and runs what builds it, as the module initializer of an application does.
    private static SchemaSnapshot SnapshotOf(
        TestOptionsProvider options,
        params AdditionalText[] files
    )
    {
        var generated = GeneratorTestHarness
            .CreateDriver(options, files)
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results[0]
            .GeneratedSources.Single(x => x.HintName == "__GoodbSchemaSnapshot.g.cs")
            .SourceText.ToString();

        var compilation = CSharpCompilation.Create(
            "Snapshot" + System.Guid.NewGuid().ToString("N"),
            [
                CSharpSyntaxTree.ParseText(
                    generated,
                    new CSharpParseOptions(LanguageVersion.Preview)
                ),
            ],
            ((string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Select(x => MetadataReference.CreateFromFile(x)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        using var assembly = new MemoryStream();
        var emitted = compilation.Emit(assembly);

        if (!emitted.Success)
        {
            throw new System.InvalidOperationException(
                string.Join("\n", emitted.Diagnostics.Select(x => x.ToString()))
            );
        }

        assembly.Position = 0;

        var build = AssemblyLoadContext
            .Default.LoadFromStream(assembly)
            .GetType("Goodb.Generated.__GoodbSchemaSnapshot")!
            .GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Static)!;

        return (SchemaSnapshot)build.Invoke(null, null)!;
    }
}
