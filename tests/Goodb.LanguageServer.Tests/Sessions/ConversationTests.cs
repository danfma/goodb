using System.Text;
using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: the conversation with a client, from initialize to exit.
public sealed class ConversationTests
{
    [Test]
    [Arguments(null, "utf-16")]
    [Arguments("utf-32,utf-16", "utf-16")]
    [Arguments("utf-16,utf-8", "utf-8")]
    [Arguments("", "utf-16")]
    public async Task Negotiates_the_encoding(string? offered, string agreed)
    {
        await using var session = await EditorSession.Open(
            new SampleProject(),
            offered?.Split(',', StringSplitOptions.RemoveEmptyEntries)
        );

        await Assert.That(session.Encoding).IsEqualTo(agreed);

        await Assert
            .That(session.Capabilities["textDocumentSync"]!["change"]!.GetValue<int>())
            .IsEqualTo(2);
    }

    [Test]
    public async Task Says_its_name_and_the_version_of_the_packages()
    {
        await using var session = EditorSession.Start(new SampleProject());

        var answer = await session.Client.Request("initialize", new JsonObject());

        var server = answer["result"]!["serverInfo"]!;
        await Assert.That(server["name"]!.GetValue<string>()).IsEqualTo("goodb-language-server");
        await Assert.That(server["version"]!.GetValue<string>()).StartsWith("0.1.0");
        await Assert.That(server["version"]!.GetValue<string>()).DoesNotContain("+");
    }

    [Test]
    public async Task Refuses_what_comes_too_early_or_too_late()
    {
        await using var session = EditorSession.Start(new SampleProject());

        var early = await session.Client.Request("textDocument/hover");
        await session.Client.Request("initialize", new JsonObject());
        var twice = await session.Client.Request("initialize", new JsonObject());
        var unknown = await session.Client.Request("textDocument/references");
        await session.Client.Request("shutdown");
        var late = await session.Client.Request("textDocument/hover");
        session.Client.Notify("exit", null);

        await Assert.That(CodeOf(early)).IsEqualTo(-32002);
        await Assert.That(CodeOf(twice)).IsEqualTo(-32600);
        await Assert.That(CodeOf(unknown)).IsEqualTo(-32601);
        await Assert.That(CodeOf(late)).IsEqualTo(-32600);
        await Assert.That(await session.Ended()).IsTrue();
    }

    [Test]
    public async Task An_exit_without_shutdown_is_not_a_goodbye()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        session.Client.Notify("exit", null);

        await Assert.That(await session.Ended()).IsFalse();
    }

    [Test]
    public async Task An_input_that_ends_inside_a_message_ends_the_session()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        session.Client.SendRaw(Encoding.ASCII.GetBytes("Content-Length: 500\r\n\r\n{\"jsonrpc\""));
        session.HangUp();

        await Assert.That(await session.Ended()).IsFalse();
    }

    [Test]
    [Arguments("{", -32700)]
    [Arguments("nothing", -32700)]
    [Arguments("", -32700)]
    [Arguments("{\"a\":1} {\"b\":2}", -32700)]
    [Arguments("[]", -32600)]
    [Arguments("7", -32600)]
    [Arguments("{}", -32600)]
    [Arguments("{\"method\":5,\"id\":9}", -32600)]
    public async Task Answers_a_malformed_message_and_goes_on(string body, int code)
    {
        await using var session = await EditorSession.Open(new SampleProject());
        var bytes = Encoding.UTF8.GetBytes(body);

        session.Client.SendRaw([
            .. Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"),
            .. bytes,
        ]);

        var refusal = await session.Client.Next(x => x["error"] is not null);
        await Assert.That(CodeOf(refusal)).IsEqualTo(code);
        await Assert.That(await Codes(session, Samples.Broken)).IsEqualTo("ORM002");
    }

    [Test]
    [Arguments("Content-Type: x\r\ncontent-length:{0}\r\n\r\n")]
    [Arguments("Hello\r\n\r\nContent-Length: {0}\r\n\r\n")]
    [Arguments("Content-Length: many\r\n\r\n{{}}Content-Length: {0}\r\n\r\n")]
    public async Task Finds_the_next_message_after_a_broken_header(string header)
    {
        await using var session = await EditorSession.Open(new SampleProject());
        var body = "{\"jsonrpc\":\"2.0\",\"id\":77,\"method\":\"x\"}";

        session.Client.SendRaw(
            Encoding.ASCII.GetBytes(
                string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    header,
                    body.Length
                ) + body
            )
        );

        var answer = await session.Client.Next(x => x["id"]?.ToString() == "77");
        await Assert.That(CodeOf(answer)).IsEqualTo(-32601);
    }

    [Test]
    public async Task A_refused_notification_is_logged_and_changes_nothing()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        await session.OpenDocument("shop.goql", Samples.Schema);

        session.Client.Notify("textDocument/didOpen", null);
        session.Client.Notify("textDocument/didClose", new JsonObject());

        var found = await session.Change(
            "shop.goql",
            session.Edit(
                "shop.goql",
                Samples.Schema.IndexOf("String", StringComparison.Ordinal),
                6,
                "Strin"
            )
        );

        await Assert.That(EditorSession.Codes(found)).IsEqualTo("ORM002");

        await Assert
            .That(session.Client.Taken.Count(x => x["method"]?.ToString() == "window/logMessage"))
            .IsEqualTo(2);
    }

    [Test]
    public async Task A_change_that_is_refused_closes_the_document()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        await session.OpenDocument("shop.goql", Samples.Broken);

        session.SendChanges("shop.goql", new JsonObject { ["text"] = null });

        // Nothing can be asked about a document that the server has closed, so this waits for what it says.
        await session.Says("shop.goql", codes: string.Empty);
    }

    private static int CodeOf(JsonObject answer) => answer["error"]!["code"]!.GetValue<int>();

    private static async Task<string> Codes(EditorSession session, string text) =>
        EditorSession.Codes(await session.OpenDocument("shop.goql", text));
}
