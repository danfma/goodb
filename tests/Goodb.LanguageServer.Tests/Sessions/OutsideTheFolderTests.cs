using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: a project above the folder that the editor opened, which the watched patterns do not reach.
public sealed class OutsideTheFolderTests
{
    private const int Changed = 2;

    private const string NotChecked =
        "<Project><PropertyGroup><GoodbMigrationChecks>false</GoodbMigrationChecks></PropertyGroup></Project>";

    [Test]
    public async Task The_files_of_a_project_above_are_read_again_when_a_document_is_opened()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        project.Save("app/.keep", string.Empty);
        await using var session = await EditorSession.Open(project, root: "app");
        await session.OpenDocument("app/units.goql", Samples.Unit);
        await session.Told();

        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        await session.OpenDocument("app/more.goql", "module other\n");

        await Assert.That((await session.Told())["app/units.goql"]).IsEqualTo("ORM011");
    }

    [Test]
    public async Task The_files_of_a_project_above_are_read_again_when_a_document_is_closed()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        project.Save("app/.keep", string.Empty);
        await using var session = await EditorSession.Open(project, root: "app");
        await session.OpenDocument("app/units.goql", Samples.Unit);
        await session.OpenDocument("app/more.goql", "module other\n");
        await session.Told();

        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        session.Close("app/more.goql");

        await Assert.That((await session.Told())["app/units.goql"]).IsEqualTo("ORM011");
    }

    [Test]
    public async Task A_shared_file_above_is_read_again_when_a_document_is_opened()
    {
        var project = new SampleProject(hasProjectFile: false);
        project.Save("Directory.Build.props", "<Project />");
        project.Save(
            "shop/Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
        );
        project.Save("shop/migrations/0001_tidy.goml", "nothing of a migration");
        await using var session = await EditorSession.Open(project, root: "shop");
        await session.OpenDocument("shop/schema.goql", Samples.Schema);
        var before = await session.Told();

        project.Save("Directory.Build.props", NotChecked);
        await session.OpenDocument("shop/more.goql", "module other\n");

        await Assert.That(before["shop/migrations/0001_tidy.goml"]).IsNotEqualTo(string.Empty);

        await Assert
            .That((await session.Told())["shop/migrations/0001_tidy.goml"])
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_client_with_relative_patterns_is_asked_to_watch_a_project_above()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        project.Save("app/.keep", string.Empty);

        await using var session = await EditorSession.Open(
            project,
            root: "app",
            relativePatterns: true
        );

        await session.OpenDocument("app/units.goql", Samples.Unit);

        // It comes before what the diagnosis says, which the open document waited for.
        var request = session.Client.Taken.Single(x =>
            x["method"]?.ToString() == "client/registerCapability"
            && Watchers(x).Any(watcher => watcher["globPattern"] is JsonObject)
        );

        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        session.Tell(Changed, "schema.goql");

        var patterns = Watchers(request)
            .Select(x => x["globPattern"]!)
            .Select(x => $"{x["baseUri"]} {x["pattern"]}")
            .ToList();

        var folder = new Uri(project.Folder).AbsoluteUri;

        await Assert.That(patterns).Contains($"{folder} **/*.goql");
        await Assert.That(patterns).Contains($"{folder} **/*.csproj");
        await Assert.That((await session.Told())["app/units.goql"]).IsEqualTo("ORM011");
    }

    [Test]
    [Arguments("Directory.Build.props")]
    [Arguments("Directory.Build.targets")]
    public async Task A_client_with_relative_patterns_is_asked_to_watch_a_shared_file_above(
        string name
    )
    {
        var project = new SampleProject(hasProjectFile: false);
        project.Save(name, "<Project />");
        project.Save(
            "shop/Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
        );

        await using var session = await EditorSession.Open(
            project,
            root: "shop",
            relativePatterns: true
        );

        await session.OpenDocument("shop/schema.goql", Samples.Schema);

        var patterns = session
            .Client.Taken.Where(x => x["method"]?.ToString() == "client/registerCapability")
            .SelectMany(Watchers)
            .Select(x => x["globPattern"])
            .OfType<JsonObject>()
            .Select(x => $"{x["baseUri"]} {x["pattern"]}")
            .ToList();

        await Assert.That(patterns).Contains($"{new Uri(project.Folder).AbsoluteUri} {name}");
    }

    [Test]
    public async Task A_project_within_the_folder_asks_for_nothing_more()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project, relativePatterns: true);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();

        await Assert
            .That(
                session.Client.Taken.Count(x =>
                    x["method"]?.ToString() == "client/registerCapability"
                )
            )
            .IsEqualTo(1);
    }

    private static IEnumerable<JsonObject> Watchers(JsonObject registration) =>
        registration["params"]!["registrations"]![0]!["registerOptions"]!["watchers"]!
            .AsArray()
            .Select(x => x!.AsObject());
}
