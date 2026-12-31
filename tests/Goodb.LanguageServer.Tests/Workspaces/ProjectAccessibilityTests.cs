using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Feature 060: the server says of 'GoodbAccessibility' what the build says.
public sealed class ProjectAccessibilityTests
{
    [Test]
    [Arguments("internal", "units.goql@1=")]
    [Arguments("public", "units.goql@1=")]
    [Arguments("friend", "units.goql@1=ORM495")]
    public async Task The_value_of_the_project_file_is_judged(string value, string expected)
    {
        using var project = new SampleProject(hasProjectFile: false);
        using var told = new ToldDiagnostics();

        project.Save(
            "Shop.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>
                <GoodbAccessibility>{value}</GoodbAccessibility>
              </PropertyGroup>
            </Project>
            """
        );

        var units = LanguageServer.Documents.Document.Open(
            DocumentUri.OfFile(project.PathOf("units.goql")),
            DocumentVersion.From(1),
            new DocumentText("module shop\nentity Dish {\n  id: Int @primary\n}\n")
        );

        var diagnosis = new WorkspaceDiagnosis(
            new FileSystemProjectStore(told),
            new AnalysisGuard(told),
            told,
            DiskSight.OfEverything()
        );

        diagnosis.Run(WorkspaceState.Empty.With(units), CancellationToken.None);

        await Assert.That(string.Join(";", told.Take())).IsEqualTo(expected);
    }
}
