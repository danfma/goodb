using System.Text.Json.Nodes;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039: what is asked while one types waits for no diagnosis, and no answer about an older text is sent.
public sealed class TypedTextTests
{
    private const string File = "units.goql";

    [Test]
    public async Task It_is_answered_while_a_diagnosis_runs()
    {
        using var typed = new TextRequest(isOfTypedText: true);
        using var follower = new HeldFollower();
        await using var session = await Open(typed, follower);

        follower.Hold();
        session.SendChanges(File, session.Edit(File, 0, 0, "// one\n"));
        await Assert.That(await follower.IsHeld()).IsTrue();

        var answer = await session.Client.Request(TextRequest.Name, About(session));

        await Assert.That(answer["result"]!.GetValue<string>()).StartsWith("// one");
        follower.LetGo();
    }

    [Test]
    public async Task An_answer_about_a_text_that_changed_meanwhile_is_not_sent()
    {
        using var typed = new TextRequest(isOfTypedText: true);
        await using var session = await Open(typed);

        // Sent by hand: two readers of the client would take each other's answers.
        session.Client.Send(Asked(98, TextRequest.Name, About(session, "hold")));
        await Assert.That(await typed.IsHeld()).IsTrue();

        session.SendChanges(File, session.Edit(File, 0, 0, "// one\n"));
        session.Client.Send(Asked(99, "test/unknown"));
        await session.Client.Next(x => x["id"]?.ToString() == "99");
        typed.LetGo();

        var answer = await session.Client.Next(x => x["id"]?.ToString() == "98");

        await Assert.That(answer["error"]!["code"]!.GetValue<int>()).IsEqualTo(-32801);
    }

    // What a completion keeps between two answers is of one thread, that of the typed text.
    [Test]
    public async Task A_document_without_an_analysis_is_still_answered_by_the_thread_of_the_typed_text()
    {
        using var typed = new TextRequest(isOfTypedText: true);
        using var follower = new HeldFollower();
        await using var session = await Open(typed, follower);

        follower.Hold();
        session.SendChanges(File, session.Edit(File, 0, 0, "// one\n"));
        await Assert.That(await follower.IsHeld()).IsTrue();

        session.Send("other.goql", "module other;\n");
        session.Client.Send(Asked(97, TextRequest.Name, About(session, "thread", "other.goql")));
        follower.LetGo();

        var answer = await session.Client.Next(x => x["id"]?.ToString() == "97");

        await Assert.That(answer["result"]!.GetValue<string>()).IsEqualTo("Typed text");
    }

    // The session answers an unknown method by itself: all that was sent before it has been taken then.
    private static JsonObject Asked(int id, string method, JsonObject? parameters = null) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };

    private static JsonObject About(
        EditorSession session,
        string? mode = null,
        string file = File
    ) =>
        new()
        {
            ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf(file) },
            ["mode"] = mode,
        };

    private static async Task<EditorSession> Open(params ILanguageRequest[] requests)
    {
        var project = new SampleProject();
        project.Save("schema.goql", AskedDocuments.Schema);
        var session = await EditorSession.Open(project, requests: requests);
        await session.OpenDocument(File, AskedDocuments.Units);

        return session;
    }
}
