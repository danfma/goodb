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
    /// <summary>The id of the request of <see cref="Ask"/>.</summary>
    public const string RequestName = "watched-files";

    // The kinds of LSP are bits: 1 is created, 2 changed and 4 deleted.
    private const int CreatedOrDeleted = 1 | 4;

    private static readonly string[] Names =
    [
        "*" + ProjectBuild.SourceExtension,
        "*" + MigrationFileName.Extension,
        "*" + MigrationFileName.FormerExtension,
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
            RequestName,
            "client/registerCapability",
            json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("registrations"u8);
                json.WriteStartObject();
                json.WriteString("id"u8, RequestName);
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

    // A folder that is deleted or moved may be told by its name alone, which none of the names holds.
    private static void WritePatterns(Utf8JsonWriter json)
    {
        json.WriteStartArray("watchers"u8);

        foreach (var name in Names)
        {
            json.WriteStartObject();
            json.WriteString("globPattern"u8, "**/" + name);
            json.WriteEndObject();
        }

        json.WriteStartObject();
        json.WriteString("globPattern"u8, "**/*"u8);
        json.WriteNumber("kind"u8, CreatedOrDeleted);
        json.WriteEndObject();
        json.WriteEndArray();
    }
}
