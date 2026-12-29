using System.Text;
using System.Text.Json.Nodes;
using Goodb.LanguageServer.Requests;

namespace Goodb.LanguageServer.Tests.Client;

/// <summary>A server in memory, and the documents that are open in it as an editor has them.</summary>
internal sealed class EditorSession : IAsyncDisposable
{
    private readonly DuplexPipe _input = new();
    private readonly DuplexPipe _output = new();
    private readonly Task<bool> _served;
    private readonly Dictionary<string, int> _versions = [];
    private readonly Dictionary<string, string> _texts = [];
    private readonly HashSet<string> _open = [];

    private int _reported;

    private EditorSession(SampleProject project, IReadOnlyList<ILanguageRequest>? requests)
    {
        Project = project;
        Client = new LanguageServerClient(_input.Writing, _output.Reading);

        _served = Task.Factory.StartNew(
            () =>
            {
                var saidGoodbye = LanguageServerHost.Run(_input.Reading, _output.Writing, requests);
                _output.Close();

                return saidGoodbye;
            },
            TaskCreationOptions.LongRunning
        );
    }

    public SampleProject Project { get; }

    public LanguageServerClient Client { get; }

    public JsonObject Capabilities { get; private set; } = [];

    public string Encoding => Capabilities["positionEncoding"]!.GetValue<string>();

    public static EditorSession Start(SampleProject project) => new(project, requests: null);

    public static async Task<EditorSession> Open(
        SampleProject project,
        string[]? encodings = null,
        bool watches = true,
        IReadOnlyList<ILanguageRequest>? requests = null,
        bool refreshesTokens = false,
        string? root = null,
        bool relativePatterns = false,
        int? processId = null,
        string[]? contentFormats = null,
        bool takesSnippets = false
    )
    {
        var session = new EditorSession(project, requests);
        var capabilities = new JsonObject();

        if (encodings is not null)
        {
            capabilities["general"] = new JsonObject
            {
                ["positionEncodings"] = new JsonArray([
                    .. encodings.Select(x => JsonValue.Create(x)),
                ]),
            };
        }

        if (watches)
        {
            capabilities["workspace"] = new JsonObject
            {
                ["didChangeWatchedFiles"] = new JsonObject
                {
                    ["dynamicRegistration"] = true,
                    ["relativePatternSupport"] = relativePatterns,
                },
            };
        }

        if (refreshesTokens)
        {
            var workspace = capabilities["workspace"] as JsonObject ?? [];
            workspace["semanticTokens"] = new JsonObject { ["refreshSupport"] = true };
            capabilities["workspace"] = workspace;
        }

        if (contentFormats is { Length: > 0 })
        {
            capabilities["textDocument"] = new JsonObject
            {
                ["hover"] = new JsonObject
                {
                    ["contentFormat"] = new JsonArray([
                        .. contentFormats.Select(x => JsonValue.Create(x)),
                    ]),
                },
            };
        }

        if (takesSnippets)
        {
            var document = capabilities["textDocument"] as JsonObject ?? [];

            document["completion"] = new JsonObject
            {
                ["completionItem"] = new JsonObject { ["snippetSupport"] = true },
            };

            capabilities["textDocument"] = document;
        }

        // As an editor, which says the folder that it has open.
        var answer = await session.Client.Request(
            "initialize",
            new JsonObject
            {
                ["rootUri"] = new Uri(
                    root is null ? project.Folder : project.PathOf(root)
                ).AbsoluteUri,
                ["capabilities"] = capabilities,
                ["processId"] = processId,
            }
        );

        session.Capabilities = answer["result"]!["capabilities"]!.AsObject();
        session.Client.Notify("initialized", new JsonObject());

        return session;
    }

    public async Task<JsonArray> OpenDocument(string name, string text)
    {
        Send(name, text);

        return await DiagnosticsOf(name);
    }

    /// <summary>Opens a document and waits for no answer.</summary>
    public void Send(string name, string text)
    {
        _open.Add(name);
        _texts[name] = text;
        _versions[name] = _versions.GetValueOrDefault(name) + 1;

        Client.Notify(
            "textDocument/didOpen",
            new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = Project.UriOf(name),
                    ["languageId"] = "goodbql",
                    ["version"] = _versions[name],
                    ["text"] = text,
                },
            }
        );
    }

    public string TextOf(string name) => _texts[name];

    /// <summary>Replaces <paramref name="length"/> characters at <paramref name="start"/>.</summary>
    public JsonObject Edit(string name, int start, int length, string replacement)
    {
        var text = _texts[name];

        var change = new JsonObject
        {
            ["range"] = new JsonObject
            {
                ["start"] = PositionOf(text, start),
                ["end"] = PositionOf(text, start + length),
            },
            ["text"] = replacement,
        };

        _texts[name] = text[..start] + replacement + text[(start + length)..];

        return change;
    }

    public async Task<JsonArray> Change(string name, params JsonObject[] changes)
    {
        SendChanges(name, changes);

        return await DiagnosticsOf(name);
    }

    public void SendChanges(string name, params JsonObject[] changes) =>
        Client.Send(ChangeMessage(name, changes));

    public JsonObject ChangeMessage(string name, params JsonObject[] changes) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "textDocument/didChange",
            ["params"] = new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = Project.UriOf(name),
                    ["version"] = ++_versions[name],
                },
                ["contentChanges"] = new JsonArray([.. changes]),
            },
        };

    public void Close(string name)
    {
        _open.Remove(name);

        Client.Notify(
            "textDocument/didClose",
            new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Project.UriOf(name) } }
        );
    }

    /// <summary>Says that files changed on the disk: 1 is new, 2 another, 3 gone.</summary>
    public void Tell(int type, params string[] names) =>
        Client.Notify(
            "workspace/didChangeWatchedFiles",
            new JsonObject
            {
                ["changes"] = new JsonArray([
                    .. names.Select(x => new JsonObject
                    {
                        ["uri"] = Project.UriOf(x),
                        ["type"] = type,
                    }),
                ]),
            }
        );

    /// <summary>The diagnostics of the last version of an open document, once they come.</summary>
    public async Task<JsonArray> DiagnosticsOf(string name)
    {
        var message = await Client.Next(x =>
            IsDiagnostics(x, name) && x["params"]!["version"]?.GetValue<int>() == _versions[name]
        );

        return message["params"]!["diagnostics"]!.AsArray();
    }

    /// <summary>
    /// The last that was said of each file that was told of since this was asked last, once all that was sent is diagnosed.
    /// </summary>
    public async Task<Dictionary<string, string>> Told()
    {
        await Diagnosed();

        var told = new Dictionary<string, string>();

        foreach (var message in Client.Taken.Skip(_reported))
        {
            if (message["method"]?.GetValue<string>() == LanguageServerClient.Diagnostics)
            {
                var uri = new Uri(message["params"]!["uri"]!.GetValue<string>()).LocalPath;

                told[Path.GetRelativePath(Project.Folder, uri)] = Codes(
                    message["params"]!["diagnostics"]!.AsArray()
                );
            }
        }

        _reported = Client.Taken.Count;

        return told;
    }

    // A question about a document is answered after the diagnosis of what came before it, and by the same thread.
    // Waiting on a fixed delay when no document is open would race against diagnosis under load.
    private async Task Diagnosed()
    {
        if (_open.FirstOrDefault() is not { } name)
        {
            throw new InvalidOperationException(
                "Told() needs an open document to synchronize with diagnosis; use Says() when no document is open."
            );
        }

        await Client.Request(
            "textDocument/hover",
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = Project.UriOf(name) },
                ["position"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
            }
        );
    }

    /// <summary>Waits until a file is said to have these problems and no others.</summary>
    public Task Says(string name, string codes) =>
        Client.Next(x =>
            IsDiagnostics(x, name) && Codes(x["params"]!["diagnostics"]!.AsArray()) == codes
        );

    private bool IsDiagnostics(JsonObject message, string name) =>
        message["method"]?.GetValue<string>() == LanguageServerClient.Diagnostics
        && message["params"]!["uri"]!.GetValue<string>() == Project.UriOf(name);

    public static string Codes(JsonArray diagnostics) =>
        string.Join(",", diagnostics.Select(x => x!["code"]!.GetValue<string>()));

    /// <summary>Where a range starts and ends, as <c>line:character-line:character</c>.</summary>
    public static string RangeOf(JsonNode diagnostic)
    {
        var range = diagnostic["range"]!;

        return $"{range["start"]!["line"]}:{range["start"]!["character"]}"
            + $"-{range["end"]!["line"]}:{range["end"]!["character"]}";
    }

    public JsonObject PositionOf(string text, int index)
    {
        var before = text[..index];
        var lineStart = before.LastIndexOfAny(['\r', '\n']) + 1;
        var line = before.Replace("\r\n", "\n").Count(x => x is '\n' or '\r');
        var onLine = before[lineStart..];

        return new JsonObject
        {
            ["line"] = line,
            ["character"] =
                Encoding == "utf-8"
                    ? System.Text.Encoding.UTF8.GetByteCount(onLine)
                    : onLine.Length,
        };
    }

    /// <summary>Says <c>shutdown</c> and <c>exit</c>.</summary>
    /// <returns>Whether the server ended as one that was told to.</returns>
    public async Task<bool> Leave()
    {
        await Client.Request("shutdown");
        Client.Notify("exit", null);

        return await Ended();
    }

    public Task<bool> Ended() => _served.WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Ends the input, as an editor that is gone.</summary>
    public void HangUp() => _input.Close();

    public async ValueTask DisposeAsync()
    {
        HangUp();
        await Ended();
        Project.Dispose();
    }
}
