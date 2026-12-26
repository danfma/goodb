using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: a folder that is there and cannot be listed keeps the files that were known of it. Not as root, who may
// list every folder, nor on Windows, which has no such mode.
public sealed class UnlistableFolderTests
{
    // May be entered and written to, so that its files can be read by name, but not listed.
    private const UnixFileMode Unlistable = UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode Listable = Unlistable | UnixFileMode.UserRead;

    [Test]
    public async Task The_files_of_a_folder_that_cannot_be_listed_are_kept()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        var project = new SampleProject();
        project.Save("model/schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project, watches: false);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();
        File.SetUnixFileMode(project.PathOf("model"), Unlistable);

        try
        {
            project.Save("model/schema.goql", Samples.Schema.Replace("name", "title"));
            // A client that does not watch has the whole disk read again.
            await session.OpenDocument("more.goql", "module other;\n");

            // Read by its name, and what it says now is taken.
            await Assert.That((await session.Told())["units.goql"]).IsEqualTo("ORM011");
        }
        finally
        {
            File.SetUnixFileMode(project.PathOf("model"), Listable);
        }
    }

    [Test]
    public async Task A_project_folder_that_cannot_be_listed_keeps_its_project()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);
        await using var session = await EditorSession.Open(project, watches: false);
        await session.OpenDocument("units.goql", Samples.Unit);
        await session.Told();
        File.SetUnixFileMode(project.Folder, Unlistable);

        try
        {
            await session.OpenDocument("more.goql", "module other;\n");

            await Assert.That((await session.Told()).Keys).DoesNotContain("units.goql");
        }
        finally
        {
            File.SetUnixFileMode(project.Folder, Listable);
        }
    }
}
