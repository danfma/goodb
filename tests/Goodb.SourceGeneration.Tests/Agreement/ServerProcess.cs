using System.Diagnostics;
using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;

namespace Goodb.SourceGeneration.Tests.Agreement;

/// <summary>The language server as an editor starts it, asked about one project after another.</summary>
internal sealed class ServerProcess : IDisposable
{
    private readonly Process _process;
    private readonly LanguageServerClient _client;

    private ServerProcess(Process process)
    {
        _process = process;
        _client = new LanguageServerClient(
            process.StandardInput.BaseStream,
            process.StandardOutput.BaseStream
        );
    }

    public static async Task<ServerProcess> Start()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "goodb-language-server.dll");

        var process = Process.Start(
            new ProcessStartInfo("dotnet", [program])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            }
        )!;

        var server = new ServerProcess(process);

        await server._client.Request(
            "initialize",
            new JsonObject { ["capabilities"] = new JsonObject() }
        );

        server._client.Notify("initialized", new JsonObject());

        return server;
    }

    /// <summary>
    /// The last that was said of each file under <paramref name="folder"/>, with one of its files open and as it is on
    /// the disk: a line for each diagnostic.
    /// </summary>
    public async Task<IReadOnlyList<string>> Say(string folder, string opened)
    {
        var uri = new Uri(opened).AbsoluteUri;
        var shown = new Dictionary<string, JsonArray>(StringComparer.Ordinal);

        _client.Notify(
            "textDocument/didOpen",
            new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = uri,
                    ["languageId"] = "goodbql",
                    ["version"] = 1,
                    ["text"] = File.ReadAllText(opened),
                },
            }
        );

        await _client.Next(x => IsAnswer(x, uri, 1, folder, shown));

        // What the other files are told comes in the same go; the next version is answered after all of it.
        _client.Notify(
            "textDocument/didChange",
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 2 },
                ["contentChanges"] = new JsonArray(),
            }
        );

        await _client.Next(x => IsAnswer(x, uri, 2, folder, shown));

        _client.Notify(
            "textDocument/didClose",
            new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } }
        );

        return [.. shown.SelectMany(x => x.Value.Select(diagnostic => Line(x.Key, diagnostic!)))];
    }

    public void Dispose()
    {
        _process.Kill();
        _process.WaitForExit();
        _process.Dispose();
    }

    private static bool IsAnswer(
        JsonObject message,
        string uri,
        int version,
        string folder,
        Dictionary<string, JsonArray> shown
    )
    {
        if (message["method"]?.GetValue<string>() != LanguageServerClient.Diagnostics)
        {
            return false;
        }

        var told = message["params"]!;
        var toldUri = told["uri"]!.GetValue<string>();
        var path = new Uri(toldUri).LocalPath;

        if (path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            shown[path] = told["diagnostics"]!.AsArray();
        }

        return toldUri == uri && told["version"]?.GetValue<int>() == version;
    }

    private static string Line(string path, JsonNode diagnostic)
    {
        var range = diagnostic["range"]!;

        return string.Join(
            " | ",
            diagnostic["code"]!.GetValue<string>(),
            diagnostic["severity"]!.GetValue<int>() == 1 ? "Error" : "Warning",
            diagnostic["message"]!.GetValue<string>(),
            path,
            $"{range["start"]!["line"]},{range["start"]!["character"]}-{range["end"]!["line"]},{range["end"]!["character"]}"
        );
    }
}
