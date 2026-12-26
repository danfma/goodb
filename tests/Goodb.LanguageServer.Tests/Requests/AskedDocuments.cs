using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;

namespace Goodb.LanguageServer.Tests.Requests;

/// <summary>A project of two files, and requests about a place of them.</summary>
internal static class AskedDocuments
{
    public const string Schema = """
        module shop;

        // Who buys *books*.
        entity User {
          id: Uuid @primary;
          name: String @column("full`name");
        }

        entity Book {
          id: Uuid @primary;
          title: String;
          owner: User;
        }

        """;

    public const string Units = """
        module shop;

        query titles(wanted: String) {
          from b in Book
          let next = b.owner.name
          where b.title == wanted
          select { next, b.title }
        }

        """;

    /// <summary>Asks about the character of <paramref name="name"/> where <paramref name="marker"/> starts.</summary>
    public static async Task<JsonObject> At(
        this EditorSession session,
        string method,
        string name,
        string marker,
        int skip = 0
    )
    {
        var text = session.TextOf(name);
        var index = text.IndexOf(marker, StringComparison.Ordinal) + skip;

        return await session.Client.Request(
            method,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf(name) },
                ["position"] = session.PositionOf(text, index),
            }
        );
    }
}
