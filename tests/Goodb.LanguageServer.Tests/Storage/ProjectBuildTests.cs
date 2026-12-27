using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Tests.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Storage;

// Feature 039: what is known of a project without its build, and which files the build would take. The exclusions and
// the root namespace are those that `dotnet msbuild -getProperty` shows for each SDK.
public sealed class ProjectBuildTests : IDisposable
{
    private const string Sqlite = "<PackageReference Include=\"Goodb.Provider.Sqlite\" />";

    private readonly SampleProject _project = new(hasProjectFile: false);
    private readonly ToldDiagnostics _log = new();

    public void Dispose()
    {
        _project.Dispose();
        _log.Dispose();
    }

    [Test]
    [Arguments("Microsoft.NET.Sdk", "a.goql,deep/bin/a.goql,deep/obj/a.goql,node_modules/a.goql")]
    [Arguments(
        "Microsoft.NET.Sdk.Worker",
        "a.goql,deep/bin/a.goql,deep/obj/a.goql,node_modules/a.goql"
    )]
    [Arguments("Microsoft.NET.Sdk.Web", "a.goql,deep/bin/a.goql,deep/obj/a.goql")]
    [Arguments("Microsoft.NET.Sdk.Razor", "a.goql,deep/bin/a.goql,deep/obj/a.goql")]
    [Arguments("Microsoft.NET.Sdk.BlazorWebAssembly", "a.goql,deep/bin/a.goql,deep/obj/a.goql")]
    public async Task The_files_of_a_project_are_those_that_its_sdk_takes(string sdk, string taken)
    {
        _project.Save("Shop.csproj", $"<Project Sdk=\"{sdk}\" />");

        foreach (
            var name in new[]
            {
                "a.goql",
                "bin/a.goql",
                "obj/a.goql",
                ".cache/a.goql",
                "deep/.git/a.goql",
                "deep/bin/a.goql",
                "deep/obj/a.goql",
                "node_modules/a.goql",
            }
        )
        {
            _project.Save(name, Samples.Schema);
        }

        await Assert.That(Files()).IsEqualTo(taken);
    }

    [Test]
    public async Task The_migrations_are_those_of_one_folder()
    {
        _project.Save("Shop.csproj", string.Empty);

        foreach (
            var name in new[]
            {
                "migrations/0001_first.goml",
                "migrations/migrations.lock",
                "migrations/old/0001_first.goml",
                "elsewhere/0001_first.goml",
            }
        )
        {
            _project.Save(name, string.Empty);
        }

        await Assert
            .That(Files())
            .IsEqualTo("migrations/0001_first.goml,migrations/migrations.lock");
    }

    [Test]
    [Arguments("", "", "My_Shop")]
    [Arguments("", "<RootNamespace>Acme.Shop</RootNamespace>", "Acme.Shop")]
    [Arguments("<RootNamespace>Acme</RootNamespace>", "", "Acme")]
    [Arguments("<RootNamespace>Acme</RootNamespace>", "<RootNamespace>Own</RootNamespace>", "Own")]
    [Arguments("<RootNamespace>Acme.$(MSBuildProjectName)</RootNamespace>", "", "Acme.My Shop")]
    [Arguments("", "<RootNamespace>$(Company).Shop</RootNamespace>", "My_Shop")]
    [Arguments("", "<!-- <RootNamespace>Old</RootNamespace> -->", "My_Shop")]
    [Arguments(
        "",
        "<Choose><When Condition=\"'$(A)' == ''\"><PropertyGroup><RootNamespace>Chosen</RootNamespace></PropertyGroup></When></Choose>",
        "My_Shop"
    )]
    [Arguments(
        "",
        "<PropertyGroup><RootNamespace>Own</RootNamespace></PropertyGroup><Choose><When Condition=\"false\" /><Otherwise>"
            + "<Choose><When Condition=\"false\" /></Choose><PropertyGroup><RootNamespace>Other</RootNamespace></PropertyGroup></Otherwise></Choose>",
        "Own"
    )]
    [Arguments(
        "",
        "<Choose><When Condition=\"false\" /></Choose><PropertyGroup><RootNamespace>After</RootNamespace></PropertyGroup>",
        "After"
    )]
    [Arguments(
        "",
        "<PropertyGroup><RootNamespace>Kept</RootNamespace></PropertyGroup><Choose Label=\"x\"><When Condition=\"false\" /></Choose>",
        "Kept"
    )]
    public async Task Reads_the_root_namespace(string shared, string own, string expected)
    {
        _project.Save("Directory.Build.props", PropertiesOf(shared));
        _project.Save("My Shop.csproj", PropertiesOf(own));

        await Assert.That(Build().RootNamespace).IsEqualTo(expected);
        await Assert.That(Build().Settings.RootNamespace).IsEqualTo(expected);
    }

    [Test]
    public async Task Says_whether_a_file_is_listed_by_exactly_its_name()
    {
        _project.Save("n\u00e3o.goql", "module shop;\n");
        var store = new FileSystemProjectStore(_log);

        await Assert.That(store.Lists(_project.PathOf("n\u00e3o.goql"))).IsTrue();
        await Assert.That(store.Lists(_project.PathOf("na\u0303o.goql"))).IsFalse();
        await Assert.That(store.Lists(_project.PathOf("gone/sim.goql"))).IsFalse();
    }

    [Test]
    [Arguments("", "<PackageReference Include=\"Goodb.Provider.Sqlite\" />", true)]
    [Arguments(
        "",
        "<ProjectReference Include=\"..\\Goodb.Provider.Sqlite\\Goodb.Provider.Sqlite.csproj\" />",
        true
    )]
    [Arguments("<PackageReference Include=\"Goodb.Provider.Sqlite\" />", "", true)]
    [Arguments(
        "<PackageReference Include=\"Goodb.Provider.PostgreSql\" />",
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" />",
        false
    )]
    [Arguments("", "<PackageReference Include=\"Goodb.Provider.PostgreSql\" />", false)]
    [Arguments("", "<!-- <PackageReference Include=\"Goodb.Provider.Sqlite\" /> -->", false)]
    [Arguments("", "", false)]
    [Arguments(
        "",
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" /><PackageReference Include=\"Goodb.Spatial.PostgreSql\" />",
        false
    )]
    [Arguments(
        "",
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" /><ProjectReference Include=\"../Data/Data.csproj\" />",
        false
    )]
    [Arguments(
        "",
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" Condition=\"'$(Lite)' == 'true'\" />",
        false
    )]
    [Arguments(
        "",
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" /></ItemGroup><Import Project=\"more.props\" /><ItemGroup>",
        false
    )]
    public async Task A_project_of_SQLite_alone_is_told_from_its_references(
        string shared,
        string own,
        bool isSqliteAlone
    )
    {
        _project.Save(
            "Directory.Build.props",
            $"<Project><ItemGroup>{shared}</ItemGroup></Project>"
        );

        _project.Save("Shop.csproj", $"<Project><ItemGroup>{own}</ItemGroup></Project>");

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsEqualTo(isSqliteAlone);
    }

    // What the files say in another way may change what is referenced, so nothing is taken from it.
    [Test]
    [Arguments("<Reference Include=\"Goodb.Provider.PostgreSql\" />")]
    [Arguments("<PackageReference Include=\"Npgsql;Goodb.Provider.PostgreSql\" />")]
    [Arguments("<PackageReference Include=\"$(Database)\" />")]
    [Arguments("<ProjectReference Include=\"@(Provider)\" />")]
    [Arguments(
        "<PackageReference Condition=\"$(Count) > 0\" Include=\"Goodb.Provider.PostgreSql\" />"
    )]
    [Arguments("<PackageReference Remove=\"Goodb.Provider.Sqlite\" />")]
    [Arguments("<PackageReference Update=\"Goodb.Provider.Sqlite\" ExcludeAssets=\"compile\" />")]
    [Arguments(
        "<Reference Include=\"Data\"><HintPath>lib/Goodb.Provider.PostgreSql.dll</HintPath></Reference>"
    )]
    [Arguments("<Reference Include=\"Data\" HintPath=\"lib/Goodb.Provider.PostgreSql.dll\" />")]
    [Arguments(
        "<Reference Include=\"Data\"><HintPath Condition=\"'$(Ci)' == ''\">lib/Goodb.Provider.PostgreSql.dll</HintPath></Reference>"
    )]
    [Arguments(
        "</ItemGroup><ItemDefinitionGroup><PackageReference><ExcludeAssets>compile</ExcludeAssets></PackageReference></ItemDefinitionGroup><ItemGroup>"
    )]
    [Arguments("</ItemGroup><Sdk Name=\"Company.Sdk\" /><ItemGroup>")]
    public async Task A_reference_beside_that_of_SQLite_that_is_not_plain_leaves_it_open(
        string other
    )
    {
        _project.Save("Directory.Build.props", ItemsOf(Sqlite));
        _project.Save("Shop.csproj", ItemsOf(other));

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsFalse();
    }

    [Test]
    [Arguments("<PackageReference Include=\"Goodb.Provider.Sqlite\" ExcludeAssets=\"compile\" />")]
    [Arguments(
        "<PackageReference Include=\"Goodb.Provider.Sqlite\"><ExcludeAssets>compile</ExcludeAssets></PackageReference>"
    )]
    [Arguments(
        "</ItemGroup><Target Name=\"Add\" Condition=\"false\"><ItemGroup><PackageReference Include=\"Goodb.Provider.Sqlite\" /></ItemGroup></Target><ItemGroup>"
    )]
    public async Task A_reference_to_SQLite_that_is_not_plain_is_none(string reference)
    {
        _project.Save("Shop.csproj", ItemsOf(reference));

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsFalse();
    }

    [Test]
    [Arguments("<PackageReference Include=\"Goodb.Provider.Sqlite\" Version=\"1.0.0\" />")]
    [Arguments(
        "<PackageReference Include=\"Goodb.Provider.Sqlite\" /><PackageReference Include=\"xunit\" PrivateAssets=\"all\" />"
    )]
    public async Task What_says_nothing_of_a_provider_changes_nothing(string references)
    {
        _project.Save("Shop.csproj", ItemsOf(references, " Sdk=\"Microsoft.NET.Sdk.Web\""));

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsTrue();
    }

    [Test]
    public async Task An_SDK_that_is_not_of_NET_leaves_the_provider_open()
    {
        _project.Save("Shop.csproj", ItemsOf(Sqlite, " Sdk=\"Company.Goodb.Sdk/1.0.0\""));

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsFalse();
    }

    [Test]
    [Arguments("Directory.Build.props")]
    [Arguments("Directory.Build.targets")]
    public async Task A_file_that_cannot_be_read_leaves_the_provider_open(string name)
    {
        // Only there can the permission to read be taken away.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _project.Save("Shop.csproj", ItemsOf(Sqlite));
        _project.Save(name, "<Project />");

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsTrue();

        File.SetUnixFileMode(_project.PathOf(name), UnixFileMode.None);

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsFalse();
    }

    // The build imports it by its name, after the project file.
    [Test]
    [Arguments("<PackageReference Include=\"Goodb.Provider.PostgreSql\" />", false)]
    [Arguments("<PackageReference Remove=\"Goodb.Provider.Sqlite\" />", false)]
    [Arguments("<Compile Remove=\"old/**\" />", true)]
    public async Task The_shared_targets_are_read_for_references(string items, bool isSqliteAlone)
    {
        _project.Save("Shop.csproj", ItemsOf(Sqlite));
        _project.Save("Directory.Build.targets", ItemsOf(items));

        await Assert.That(Build().Settings.RunsOnSqliteAlone).IsEqualTo(isSqliteAlone);
        await Assert.That(Build().IsSetBy(_project.PathOf("Directory.Build.targets"))).IsTrue();
    }

    private static string ItemsOf(string items, string sdk = "") =>
        $"<Project{sdk}><ItemGroup>{items}</ItemGroup></Project>";

    private static string PropertiesOf(string properties) =>
        $"<Project><PropertyGroup>{properties}</PropertyGroup></Project>";

    private ProjectBuild Build() =>
        new FileSystemProjectStore(_log).BuildOf(ProjectFolder.From(_project.Folder));

    private string Files() =>
        string.Join(
            ",",
            new FileSystemProjectStore(_log)
                .FilesOf(Build())
                .Files.Select(x => Path.GetRelativePath(_project.Folder, x).Replace('\\', '/'))
        );
}
