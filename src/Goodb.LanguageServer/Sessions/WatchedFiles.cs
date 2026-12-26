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
    /// <summary>The id of the request of <see cref="Ask"/>, and the start of that of each that follows.</summary>
    public const string RequestName = "watched-files";

    private const string Method = "client/registerCapability";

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

    /// <summary>Whether a client takes a pattern that is relative to a folder.</summary>
    public static bool TakesRelativePatterns(JsonValue initialization) =>
        initialization
            .Property("capabilities"u8)
            .Property("workspace"u8)
            .Property("didChangeWatchedFiles"u8)
            .Property("relativePatternSupport"u8)
            .IsTrue;

    /// <summary>Asks for them; the client has no other way to know which they are.</summary>
    public static void Ask(MessageWriter client) =>
        Register(client, RequestName, json => WritePatterns(json, baseUri: null));

    /// <summary>Asks for those of a project that is not among the folders that the client has open.</summary>
    public static void AskForProject(MessageWriter client, string id, string folder) =>
        Register(client, id, json => WritePatterns(json, DocumentUri.OfFile(folder)));

    /// <summary>Asks for the shared file of a folder that is not among those that the client has open.</summary>
    public static void AskForSharedFile(MessageWriter client, string id, string folder) =>
        Register(
            client,
            id,
            json =>
            {
                json.WriteStartArray("watchers"u8);
                WriteWatcher(json, ProjectBuild.SharedFileName, DocumentUri.OfFile(folder));
                json.WriteEndArray();
            }
        );

    /// <summary>Whether a file is one of them: a client may tell of others too.</summary>
    public static bool Holds(DocumentUri uri)
    {
        var name = Path.GetFileName(uri.Path);

        return Names.Any(x => FileSystemName.MatchesSimpleExpression(x, name, ignoreCase: false));
    }

    private static void Register(MessageWriter client, string id, Action<Utf8JsonWriter> options) =>
        client.Request(
            id,
            Method,
            json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("registrations"u8);
                json.WriteStartObject();
                json.WriteString("id"u8, id);
                json.WriteString("method"u8, "workspace/didChangeWatchedFiles"u8);
                json.WriteStartObject("registerOptions"u8);
                options(json);
                json.WriteEndObject();
                json.WriteEndObject();
                json.WriteEndArray();
                json.WriteEndObject();
            }
        );

    // A folder that is deleted or moved may be told by its name alone, which none of the names holds.
    private static void WritePatterns(Utf8JsonWriter json, DocumentUri? baseUri)
    {
        json.WriteStartArray("watchers"u8);

        foreach (var name in Names)
        {
            WriteWatcher(json, "**/" + name, baseUri);
        }

        WriteWatcher(json, "**/*", baseUri, CreatedOrDeleted);
        json.WriteEndArray();
    }

    // A pattern that is relative to a folder is an object with both.
    private static void WriteWatcher(
        Utf8JsonWriter json,
        string pattern,
        DocumentUri? baseUri,
        int? kind = null
    )
    {
        json.WriteStartObject();

        if (baseUri is { } folder)
        {
            json.WriteStartObject("globPattern"u8);
            json.WriteString("baseUri"u8, folder.Value);
            json.WriteString("pattern"u8, pattern);
            json.WriteEndObject();
        }
        else
        {
            json.WriteString("globPattern"u8, pattern);
        }

        if (kind is { } bits)
        {
            json.WriteNumber("kind"u8, bits);
        }

        json.WriteEndObject();
    }
}
