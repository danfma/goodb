using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039, second slice: requests, each a type of its own, answered from the snapshot of the project.
public sealed class RequestTests : IDisposable
{
    private const int Cancelled = -32800;
    private const int ContentModified = -32801;
    private const int Failed = -32603;

    private readonly TextRequest _request = new();

    public void Dispose() => _request.Dispose();

    [Test]
    public async Task A_request_announces_its_capability()
    {
        await using var session = await Open();

        await Assert.That(session.Capabilities["testTextProvider"]!.GetValue<bool>()).IsTrue();
    }

    [Test]
    public async Task The_answer_has_the_text_of_the_last_edit()
    {
        await using var session = await Open();
        session.Send("units.goql", Samples.Unit);

        session.SendChanges("units.goql", session.Edit("units.goql", 0, 0, "# edited\n"));

        var answer = await Ask(session, "units.goql");

        await Assert
            .That(answer["result"]!.GetValue<string>())
            .IsEqualTo("# edited\n" + Samples.Unit);
    }

    [Test]
    public async Task A_document_that_is_not_open_has_no_answer()
    {
        await using var session = await Open();

        var answer = await Ask(session, "units.goql");

        await Assert.That(answer.ContainsKey("result")).IsTrue();
        await Assert.That(answer["result"]).IsNull();
    }

    [Test]
    public async Task A_follower_that_fails_does_not_cost_the_analysis()
    {
        await using var session = await EditorSession.Open(
            new SampleProject(),
            requests: [new ThrowingFollower(), _request]
        );
        session.Send("units.goql", Samples.Unit);

        var answer = await Ask(session, "units.goql");

        await Assert.That(answer["result"]?.GetValue<string>()).IsEqualTo(Samples.Unit);
    }

    [Test]
    public async Task A_request_without_a_document_is_refused()
    {
        await using var session = await Open();

        var answer = await session.Client.Request(TextRequest.Name, new JsonObject());

        await Assert.That(CodeOf(answer)).IsEqualTo(-32602);
    }

    [Test]
    public async Task A_waiting_request_that_is_cancelled_is_told_so()
    {
        await using var session = await Open();
        session.Send("units.goql", Samples.Unit);
        session.Client.Send(Request(100, session, "units.goql", "hold"));
        await Assert.That(await _request.IsHeld()).IsTrue();

        session.Client.Send(Request(101, session, "units.goql"));
        session.Client.Notify("$/cancelRequest", new JsonObject { ["id"] = 101 });
        var cancelled = await session.Client.Next(x => IdOf(x) == "101");
        _request.LetGo();

        await Assert.That(CodeOf(cancelled)).IsEqualTo(Cancelled);
        await session.Client.Next(x => IdOf(x) == "100");
    }

    [Test]
    public async Task A_waiting_request_whose_document_changes_is_told_so()
    {
        await using var session = await Open();
        session.Send("units.goql", Samples.Unit);
        session.Client.Send(Request(100, session, "units.goql", "hold"));
        await Assert.That(await _request.IsHeld()).IsTrue();

        session.Client.Send(Request(101, session, "units.goql"));
        session.SendChanges("units.goql", session.Edit("units.goql", 0, 0, "# edited\n"));
        // What is answered at once shows that the edit was taken.
        await session.Client.Request("textDocument/unknown");
        _request.LetGo();
        var outdated = await session.Client.Next(x => IdOf(x) == "101");

        await Assert.That(CodeOf(outdated)).IsEqualTo(ContentModified);
    }

    [Test]
    public async Task A_waiting_request_is_refused_before_the_goodbye()
    {
        await using var session = await Open();
        session.Send("units.goql", Samples.Unit);
        session.Client.Send(Request(100, session, "units.goql", "hold"));
        await Assert.That(await _request.IsHeld()).IsTrue();

        session.Client.Send(Request(101, session, "units.goql"));
        await session.Client.Request("shutdown");

        await Assert
            .That(session.Client.Taken.Where(x => IdOf(x) == "101").Select(CodeOf))
            .IsEquivalentTo([Cancelled]);
        _request.LetGo();
    }

    [Test]
    public async Task An_answer_that_fails_says_so_and_the_server_goes_on()
    {
        await using var session = await Open();
        session.Send("units.goql", Samples.Unit);

        var failed = await session.Client.Request(
            TextRequest.Name,
            Parameters(session, "units.goql", "fail")
        );
        var answer = await Ask(session, "units.goql");

        await Assert.That(CodeOf(failed)).IsEqualTo(Failed);
        await Assert.That(answer["result"]!.GetValue<string>()).IsEqualTo(Samples.Unit);
    }

    private async Task<EditorSession> Open()
    {
        var project = new SampleProject();
        project.Save("schema.goql", Samples.Schema);

        return await EditorSession.Open(project, requests: [_request]);
    }

    private static Task<JsonObject> Ask(EditorSession session, string name) =>
        session.Client.Request(TextRequest.Name, Parameters(session, name, mode: null));

    private static JsonObject Parameters(EditorSession session, string name, string? mode)
    {
        var parameters = new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf(name) },
        };

        if (mode is not null)
        {
            parameters["mode"] = mode;
        }

        return parameters;
    }

    private static JsonObject Request(
        int id,
        EditorSession session,
        string name,
        string? mode = null
    ) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = TextRequest.Name,
            ["params"] = Parameters(session, name, mode),
        };

    private static string? IdOf(JsonObject message) =>
        message["method"] is null ? message["id"]?.ToString() : null;

    private static int CodeOf(JsonObject message) => message["error"]!["code"]!.GetValue<int>();
}
