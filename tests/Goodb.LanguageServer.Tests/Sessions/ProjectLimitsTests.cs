using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: what the server cannot read of a project as its build does, and says in the log.
public sealed class ProjectLimitsTests
{
    [Test]
    [Arguments("EnableDefaultGoodbItems")]
    [Arguments("EnableDefaultItems")]
    public async Task A_project_that_takes_no_file_by_default_is_not_judged(string property)
    {
        var project = new SampleProject();

        project.Save(
            "Shop.csproj",
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql</GoodbDatabases><{property}>false</{property}></PropertyGroup></Project>"
        );

        project.Save("wrong.goql", Samples.Broken);
        await using var session = await EditorSession.Open(project);

        var diagnostics = await session.OpenDocument("units.goql", Samples.Unit);
        var told = await session.Told();

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(told.Keys).DoesNotContain("wrong.goql");

        await Assert
            .That(Logged(session))
            .Contains("EnableDefaultGoodbItems is false, so the project is not judged");
    }

    [Test]
    public async Task A_project_that_takes_its_goql_files_by_default_is_judged()
    {
        var project = new SampleProject();

        project.Save(
            "Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql</GoodbDatabases><EnableDefaultItems>false</EnableDefaultItems>"
                + "<EnableDefaultGoodbItems>true</EnableDefaultGoodbItems></PropertyGroup></Project>"
        );

        await using var session = await EditorSession.Open(project);

        var diagnostics = await session.OpenDocument("units.goql", Samples.Unit);

        await Assert.That(EditorSession.Codes(diagnostics)).IsEqualTo("ORM010");
    }

    [Test]
    public async Task Of_several_project_files_the_one_that_counts_is_said_once()
    {
        var project = new SampleProject();
        project.Save(
            "Another.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
        );
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.OpenDocument("more.goql", "module other\n");
        await session.Told();

        var said = Logged(session)
            .Split('\n')
            .Count(x => x.Contains("Another.csproj counts", StringComparison.Ordinal));

        await Assert.That(said).IsEqualTo(1);
    }

    private static string Logged(EditorSession session) =>
        string.Join(
            "\n",
            session
                .Client.Taken.Where(x => x["method"]?.ToString() == "window/logMessage")
                .Select(x => x["params"]!["message"]!.GetValue<string>())
        );
}
