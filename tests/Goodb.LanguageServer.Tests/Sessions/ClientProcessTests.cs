using System.Diagnostics;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: the server ends when the process that `initialize` names ends, as LSP asks. Not on Windows, which has no
// `sleep`.
public sealed class ClientProcessTests
{
    [Test]
    public async Task The_server_ends_when_the_process_of_the_client_ends()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var client = Process.Start("sleep", "120");

        await using var session = await EditorSession.Open(
            new SampleProject(),
            processId: client.Id
        );

        await session.OpenDocument("schema.goql", Samples.Schema);

        client.Kill();

        // Without `shutdown`, it was not told to.
        await Assert.That(await session.Ended()).IsFalse();
    }

    [Test]
    public async Task The_server_ends_when_the_process_of_the_client_has_ended_already()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var client = Process.Start("sleep", "0");
        await client.WaitForExitAsync();

        await using var session = await EditorSession.Open(
            new SampleProject(),
            processId: client.Id
        );

        await Assert.That(await session.Ended()).IsFalse();
    }

    [Test]
    public async Task The_server_stays_while_the_process_of_the_client_does()
    {
        await using var session = await EditorSession.Open(
            new SampleProject(),
            processId: Environment.ProcessId
        );

        await session.OpenDocument("schema.goql", Samples.Schema);

        await Assert.That(await session.Leave()).IsTrue();
    }
}
