using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// Reads what the client sends about documents. Each method throws a <see cref="MalformedMessageException"/> when what it
/// reads is not there or is not valid.
/// </summary>
internal static class DocumentParameters
{
    // The type of a change of a file that neither came nor went.
    private const int Changed = 2;

    /// <summary>The names of the encodings that the client offers; none from an old client, which knows only one.</summary>
    public static List<string> ReadEncodings(JsonValue initialization)
    {
        var offered = initialization
            .Property("capabilities"u8)
            .Property("general"u8)
            .Property("positionEncodings"u8);

        var names = new List<string>();

        if (!offered.Exists || offered.IsNull)
        {
            return names;
        }

        foreach (var name in offered)
        {
            names.Add(name.Text());
        }

        return names;
    }

    /// <summary>
    /// The paths of the folders that the client has open: <c>workspaceFolders</c>, or else <c>rootUri</c>. None when it
    /// names none.
    /// </summary>
    public static List<string> ReadOpenFolders(JsonValue initialization)
    {
        var folders = initialization.Property("workspaceFolders"u8);
        var uris = new List<DocumentUri>();

        if (folders.Exists && !folders.IsNull)
        {
            foreach (var folder in folders)
            {
                uris.Add(ReadUri(folder));
            }
        }
        else if (initialization.Property("rootUri"u8) is { IsText: true } root)
        {
            var uri = root.Text();
            uris.Add(Valid(() => DocumentUri.From(uri)));
        }

        return [.. uris.Where(x => x.IsFile).Select(x => x.Path)];
    }

    /// <summary>The process of the client; <see langword="null"/> when it names none.</summary>
    public static int? ReadProcessId(JsonValue initialization)
    {
        var id = initialization.Property("processId"u8);

        return id.Exists && !id.IsNull ? id.Integer() : null;
    }

    /// <summary>The document that is opened, whole.</summary>
    public static Document ReadDocument(JsonValue parameters) =>
        Document.Open(
            ReadIdentifier(parameters),
            ReadVersion(parameters),
            new DocumentText(parameters.Property("textDocument"u8).Property("text"u8).Text())
        );

    /// <summary>Which document it is about.</summary>
    public static DocumentUri ReadIdentifier(JsonValue parameters) =>
        ReadUri(parameters.Property("textDocument"u8));

    /// <summary>The version that the document has now.</summary>
    public static DocumentVersion ReadVersion(JsonValue parameters) =>
        DocumentVersion.From(parameters.Property("textDocument"u8).Property("version"u8).Integer());

    /// <summary>What changed on the disk.</summary>
    public static List<DiskChange> ReadDiskChanges(JsonValue parameters)
    {
        var changes = new List<DiskChange>();

        foreach (var change in parameters.Property("changes"u8))
        {
            changes.Add(
                new DiskChange(ReadUri(change), change.Property("type"u8).Integer() != Changed)
            );
        }

        return changes;
    }

    public static List<ContentChange> ReadChanges(JsonValue parameters)
    {
        var changes = new List<ContentChange>();

        foreach (var change in parameters.Property("contentChanges"u8))
        {
            changes.Add(
                new ContentChange(
                    ReadRange(change.Property("range"u8)),
                    change.Property("text"u8).Text()
                )
            );
        }

        return changes;
    }

    private static DocumentUri ReadUri(JsonValue holder)
    {
        var uri = holder.Property("uri"u8).Text();

        return Valid(() => DocumentUri.From(uri));
    }

    // Without a range, the change is the whole text.
    private static TextRange? ReadRange(JsonValue range)
    {
        if (!range.Exists || range.IsNull)
        {
            return null;
        }

        var start = ReadPosition(range.Property("start"u8));
        var end = ReadPosition(range.Property("end"u8));

        return Valid(() => TextRange.From(start, end));
    }

    private static TextPosition ReadPosition(JsonValue position)
    {
        var line = position.Property("line"u8).Integer();
        var character = position.Property("character"u8).Integer();

        return Valid(() => TextPosition.From(line, character));
    }

    // What a value object refuses here is what the client wrote.
    private static T Valid<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException exception)
        {
            throw new MalformedMessageException(exception.Message);
        }
    }
}
