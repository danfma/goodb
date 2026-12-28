using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Feature 077: the server says of 'GoodbDatabase' what the build says.
public sealed class ProjectDatabaseTests
{
    [Test]
    [Arguments("", "units.goql@1=ORM132")]
    [Arguments("PostgreSql", "units.goql@1=")]
    [Arguments("postgresql", "units.goql@1=")]
    [Arguments(" POSTGRESQL ", "units.goql@1=")]
    [Arguments("Sqlite", "units.goql@1=ORM564,ORM132")]
    public async Task The_value_of_the_project_file_is_judged(string value, string expected)
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save(
            "Shop.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <GoodbDatabase>{value}</GoodbDatabase>
              </PropertyGroup>
            </Project>
            """
        );

        await Assert.That(Diagnose(project)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("", "units.goql@1=")]
    [Arguments("<GoodbDatabase></GoodbDatabase>", "units.goql@1=ORM132")]
    [Arguments("<GoodbDatabase />", "units.goql@1=ORM132")]
    [Arguments("<GoodbDatabase/>", "units.goql@1=ORM132")]
    [Arguments("<GoodbDatabase>$(Other)</GoodbDatabase>", "units.goql@1=ORM132")]
    [Arguments("<GoodbDatabase>Sqlite</GoodbDatabase>", "units.goql@1=ORM564,ORM132")]
    public async Task A_project_inherits_or_overrides_Directory_Build_props(
        string overrideProperty,
        string expected
    )
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save(
            "Directory.Build.props",
            """
            <Project>
              <PropertyGroup>
                <GoodbDatabase>PostgreSql</GoodbDatabase>
              </PropertyGroup>
            </Project>
            """
        );

        project.Save(
            "Shop.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {overrideProperty}
              </PropertyGroup>
            </Project>
            """
        );

        await Assert.That(Diagnose(project)).IsEqualTo(expected);
    }

    private static string Diagnose(SampleProject project)
    {
        using var told = new ToldDiagnostics();

        var units = LanguageServer.Documents.Document.Open(
            DocumentUri.OfFile(project.PathOf("units.goql")),
            DocumentVersion.From(1),
            new DocumentText(
                "module shop;\n@check(price * 2 > 0)\nentity Dish {\n  id: Int @primary;\n  price: Decimal;\n}\n"
            )
        );

        var diagnosis = new WorkspaceDiagnosis(
            new FileSystemProjectStore(told),
            new AnalysisGuard(told),
            told,
            DiskSight.OfEverything()
        );

        diagnosis.Run(WorkspaceState.Empty.With(units), CancellationToken.None);

        return string.Join(";", told.Take());
    }
}
