using System.IO.Enumeration;
using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Protocol;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Sessions;

/// <summary>The files whose changes on the disk the server asks the client to tell of.</summary>
internal static class WatchedFiles
{
    private static readonly string[] Names =
    [
        "*" + ProjectBuild.SourceExtension,
        "*" + MigrationFileName.Extension,
        MigrationLock.FileName,
        ProjectBuild.ProjectFilePattern,
        ProjectBuild.SharedFileName,
    ];

    /// <summary>Whether a client takes the request of <see cref="Ask"/>.</summary>
    public static bool AreOffered(JsonValue initialization) =>
        initialization
            .Property("capabilities"u8)
            .Property("workspace"u8)
            .Property("didChangeWatchedFiles"u8)
            .Property("dynamicRegistration"u8)
            .IsTrue;

    /// <summary>Asks for them; the client has no other way to know which they are.</summary>
    public static void Ask(MessageWriter client) =>
        client.Request(
            "watched-files",
            "client/registerCapability",
            json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("registrations"u8);
                json.WriteStartObject();
                json.WriteString("id"u8, "watched-files"u8);
                json.WriteString("method"u8, "workspace/didChangeWatchedFiles"u8);
                json.WriteStartObject("registerOptions"u8);
                WritePatterns(json);
                json.WriteEndObject();
                json.WriteEndObject();
                json.WriteEndArray();
                json.WriteEndObject();
            }
        );

    /// <summary>Whether a file is one of them: a client may tell of others too.</summary>
    public static bool Holds(DocumentUri uri)
    {
        var name = Path.GetFileName(uri.Path);

        return Names.Any(x => FileSystemName.MatchesSimpleExpression(x, name, ignoreCase: false));
    }

    private static void WritePatterns(Utf8JsonWriter json)
    {
        json.WriteStartArray("watchers"u8);

        foreach (var name in Names)
        {
            json.WriteStartObject();
            json.WriteString("globPattern"u8, "**/" + name);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }
}
