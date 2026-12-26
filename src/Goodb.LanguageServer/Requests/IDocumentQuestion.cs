using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Requests;

/// <summary>What one request asks about one document.</summary>
internal interface IDocumentQuestion
{
    DocumentUri Document { get; }

    /// <summary>Finds the answer in an analysis of the document, and returns what writes it: one JSON value.</summary>
    Action<Utf8JsonWriter> Answer(AnalyzedSource source);
}
