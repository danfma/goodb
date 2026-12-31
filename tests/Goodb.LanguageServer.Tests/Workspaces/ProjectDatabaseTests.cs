using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Features 077 and 095: the server says of 'GoodbDatabases' what the build says.
public sealed class ProjectDatabaseTests
{
    [Test]
    [Arguments("", "units.goql@1=ORM680,ORM132")]
    [Arguments("PostgreSql;Sqlite", "units.goql@1=ORM132")]
    [Arguments("Sqlite", "units.goql@1=ORM132")]
    [Arguments("$(Other)", "units.goql@1=ORM132")]
    [Arguments("PostgreSql", "units.goql@1=")]
    [Arguments("postgresql", "units.goql@1=")]
    [Arguments(" POSTGRESQL ", "units.goql@1=")]
    [Arguments("PostgreSql%3BSqlite", "units.goql@1=ORM132")]
    [Arguments("PostgreSql%3b%0APostgreSql", "units.goql@1=")]
    [Arguments("MySql", "units.goql@1=ORM564,ORM132")]
    [Arguments("MySql%3BSqlite", "units.goql@1=ORM564,ORM132")]
    public async Task The_value_of_the_project_file_is_judged(string value, string expected)
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save(
            "Shop.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <GoodbDatabases>{value}</GoodbDatabases>
              </PropertyGroup>
            </Project>
            """
        );

        await Assert.That(Diagnose(project)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("", "units.goql@1=")]
    [Arguments("<GoodbDatabases></GoodbDatabases>", "units.goql@1=ORM680,ORM132")]
    [Arguments("<GoodbDatabases />", "units.goql@1=ORM680,ORM132")]
    [Arguments("<GoodbDatabases/>", "units.goql@1=ORM680,ORM132")]
    [Arguments("<GoodbDatabases>$(Other)</GoodbDatabases>", "units.goql@1=ORM132")]
    [Arguments("<GoodbDatabases>MySql</GoodbDatabases>", "units.goql@1=ORM564,ORM132")]
    [Arguments("<GoodbDatabase>PostgreSql</GoodbDatabase>", "units.goql@1=ORM681")]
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
                <GoodbDatabases>PostgreSql</GoodbDatabases>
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

    // What only MSBuild knows is not taken for a project that says nothing.
    [Test]
    [Arguments("", "units.goql@1=ORM680,ORM132")]
    [Arguments(
        "<!-- <GoodbDatabases>PostgreSql</GoodbDatabases> -->",
        "units.goql@1=ORM680,ORM132"
    )]
    [Arguments("<Import Project=\"../databases.props\" />", "units.goql@1=ORM132")]
    [Arguments(
        "<PropertyGroup Condition=\"'$(A)' == ''\"><GoodbDatabases>Sqlite</GoodbDatabases></PropertyGroup>",
        "units.goql@1=ORM132"
    )]
    [Arguments(
        "<PropertyGroup><GoodbDatabases Condition=\"'$(A)' == ''\">Sqlite</GoodbDatabases></PropertyGroup>",
        "units.goql@1=ORM132"
    )]
    public async Task A_project_that_may_say_them_elsewhere_is_not_told_so(
        string content,
        string expected
    )
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save("Shop.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">{content}</Project>");

        await Assert.That(Diagnose(project)).IsEqualTo(expected);
    }

    // The build reads Directory.Build.targets after the project file, so what it says wins.
    [Test]
    [Arguments("", "<GoodbDatabases>PostgreSql</GoodbDatabases>", "units.goql@1=")]
    [Arguments(
        "<GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>",
        "<GoodbDatabases>PostgreSql</GoodbDatabases>",
        "units.goql@1="
    )]
    [Arguments(
        "<GoodbDatabases>PostgreSql</GoodbDatabases>",
        "<GoodbDatabases>Sqlite</GoodbDatabases>",
        "units.goql@1=ORM132"
    )]
    [Arguments(
        "<GoodbDatabases>PostgreSql</GoodbDatabases>",
        "<GoodbDatabases />",
        "units.goql@1=ORM680,ORM132"
    )]
    [Arguments("", "<GoodbDatabase>PostgreSql</GoodbDatabase>", "units.goql@1=ORM681")]
    public async Task The_shared_targets_have_the_last_word_on_the_databases(
        string inProject,
        string inTargets,
        string expected
    )
    {
        using var project = new SampleProject(hasProjectFile: false);
        project.Save("Shop.csproj", PropertiesOf(inProject));
        project.Save("Directory.Build.targets", PropertiesOf(inTargets));

        await Assert.That(Diagnose(project)).IsEqualTo(expected);
    }

    // A property that a target sets is not there when the build hands the databases over.
    [Test]
    public async Task What_a_target_sets_is_not_read()
    {
        using var project = new SampleProject(hasProjectFile: false);
        project.Save("Shop.csproj", "<Project />");

        project.Save(
            "Directory.Build.targets",
            """
            <Project>
              <Target Name="Late" AfterTargets="Build">
                <PropertyGroup>
                  <GoodbDatabases>PostgreSql</GoodbDatabases>
                </PropertyGroup>
              </Target>
            </Project>
            """
        );

        await Assert.That(Diagnose(project)).IsEqualTo("units.goql@1=ORM132");
    }

    [Test]
    public async Task What_a_target_of_the_project_file_sets_is_not_read()
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save(
            "Shop.csproj",
            """
            <Project>
              <PropertyGroup>
                <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>
              </PropertyGroup>
              <Target Name="Late" AfterTargets="Build">
                <PropertyGroup>
                  <GoodbDatabases>PostgreSql</GoodbDatabases>
                </PropertyGroup>
              </Target>
            </Project>
            """
        );

        await Assert.That(Diagnose(project)).IsEqualTo("units.goql@1=ORM132");
    }

    // MSBuild ignores the case of a name, and a former name that only the build knows is its to tell.
    [Test]
    [Arguments("<goodbdatabases Condition=\"'$(A)' == ''\">Sqlite</goodbdatabases>")]
    [Arguments("<GoodbDatabase Condition=\"'$(A)' == ''\">Sqlite</GoodbDatabase>")]
    [Arguments("<goodbDatabase>$(Other)</goodbDatabase>")]
    public async Task What_only_the_build_knows_under_another_spelling_is_not_told_as_missing(
        string property
    )
    {
        using var project = new SampleProject(hasProjectFile: false);
        project.Save("Shop.csproj", PropertiesOf(property));

        await Assert.That(Diagnose(project)).IsEqualTo("units.goql@1=ORM132");
    }

    private static string PropertiesOf(string properties) =>
        $"<Project><PropertyGroup>{properties}</PropertyGroup></Project>";

    private static string Diagnose(SampleProject project)
    {
        using var told = new ToldDiagnostics();

        var units = LanguageServer.Documents.Document.Open(
            DocumentUri.OfFile(project.PathOf("units.goql")),
            DocumentVersion.From(1),
            new DocumentText(
                "module shop\nentity Dish {\n  id: Int @primary\n  price: Decimal @check(price * 2 > 0)\n}\n"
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
