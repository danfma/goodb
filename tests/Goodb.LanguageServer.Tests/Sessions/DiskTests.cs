using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: what changes on the disk, outside of the documents that are open.
public sealed class DiskTests
{
    private const int Created = 1;
    private const int Changed = 2;
    private const int Deleted = 3;

    [Test]
    public async Task Asks_to_be_told_of_the_files_it_reads_and_of_what_comes_and_goes()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        var request = await session.Client.Next(x =>
            x["method"]?.ToString() == "client/registerCapability"
        );

        var watchers = request["params"]!["registrations"]![0]!["registerOptions"]!["watchers"]!
            .AsArray()
            .Select(x => $"{x!["globPattern"]}:{x["kind"]?.ToString() ?? "7"}");

        await Assert
            .That(string.Join(" ", watchers))
            .IsEqualTo(
                $"**/*.goql:7 **/*{MigrationFileName.Extension}:7 "
                    + $"**/*{MigrationFileName.FormerExtension}:7 **/{MigrationLock.FileName}:7 "
                    + "**/*.csproj:7 **/Directory.Build.props:7 **/Directory.Build.targets:7 **/*:5"
            );
    }

    [Test]
    public async Task A_file_that_changes_outside_of_the_editor_is_read_again()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();

        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        session.Tell(Changed, "schema.goql");
        var changed = await session.Told();
        project.Save("new.goql", Samples.Schema);
        session.Tell(Created, "new.goql");
        var created = await session.Told();
        project.Delete("new.goql");
        session.Tell(Deleted, "new.goql");
        var deleted = await session.Told();

        await Assert.That(changed["units.goql"]).IsEqualTo("ORM011");
        // The new file comes first by its path, so its entity is the one that counts while it is there.
        await Assert.That(created["units.goql"]).IsEqualTo(string.Empty);
        await Assert.That(created["schema.goql"]).IsEqualTo("ORM013");
        await Assert.That(deleted["units.goql"]).IsEqualTo("ORM011");
        await Assert.That(deleted["schema.goql"]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_folder_that_is_deleted_takes_its_problems_with_it()
    {
        var project = new SampleProject();
        project.Save("old/wrong.goql", Samples.Broken);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", "module other\n");
        var before = await session.Told();

        project.DeleteFolder("old");
        session.Tell(Deleted, "old");

        await Assert.That(before["old/wrong.goql"]).IsEqualTo("ORM002");
        await Assert.That((await session.Told())["old/wrong.goql"]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_folder_that_comes_brings_its_files()
    {
        var project = new SampleProject();
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();

        project.Save("new/schema.goql", Samples.Schema);
        session.Tell(Created, "new");

        await Assert.That((await session.Told())["units.goql"]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task What_is_built_is_not_looked_at()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();
        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));

        project.Save("obj/Debug/x.dll", string.Empty);
        session.Tell(Created, "obj/Debug", "obj/Debug/x.dll");

        await Assert.That(await session.Told()).IsEmpty();
    }

    [Test]
    public async Task A_web_project_passes_over_the_packages_of_node()
    {
        var project = new SampleProject();
        project.Save(
            "Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
        );
        project.Save("node_modules/package/wrong.goql", Samples.Broken);
        await using var session = await EditorSession.Open(project);

        await session.OpenDocument("shop.goql", Samples.Schema);

        await Assert
            .That((await session.Told()).Keys)
            .DoesNotContain("node_modules/package/wrong.goql");
    }

    [Test]
    public async Task A_project_that_changes_its_sdk_is_read_again()
    {
        var project = new SampleProject();
        project.Save("node_modules/wrong.goql", Samples.Broken);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", "module other\n");
        var library = await session.Told();

        project.Save(
            "Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
        );
        session.Tell(Changed, "Shop.csproj");

        await Assert.That(library["node_modules/wrong.goql"]).IsEqualTo("ORM002");

        await Assert
            .That((await session.Told())["node_modules/wrong.goql"])
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_client_that_refuses_to_watch_has_the_disk_read_when_a_file_is_opened()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project);

        var request = await session.Client.Next(x =>
            x["method"]?.ToString() == "client/registerCapability"
        );

        session.Client.Send(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = request["id"]!.DeepClone(),
                ["error"] = new JsonObject { ["code"] = -32603, ["message"] = "too many files" },
            }
        );

        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();
        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        await session.OpenDocument("more.goql", "module other\n");

        await Assert.That((await session.Told())["units.goql"]).IsEqualTo("ORM011");
    }

    [Test]
    public async Task A_client_that_cannot_watch_has_the_disk_read_when_a_file_is_opened()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project, watches: false);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();

        project.Save("schema.goql", Samples.Schema.Replace("name", "title"));
        await session.OpenDocument("more.goql", "module other\n");

        await Assert.That((await session.Told())["units.goql"]).IsEqualTo("ORM011");

        await Assert
            .That(
                session.Client.Taken.Any(x =>
                    x["method"]?.ToString() == "client/registerCapability"
                )
            )
            .IsFalse();
    }
}
