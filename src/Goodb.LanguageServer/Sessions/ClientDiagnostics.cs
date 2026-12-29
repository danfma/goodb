using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.LanguageServer.Sessions;

/// <summary>Tells the client of the diagnostics, with <c>textDocument/publishDiagnostics</c>.</summary>
internal sealed class ClientDiagnostics(MessageWriter client, PositionEncoding encoding)
    : IDiagnosticAudience
{
    private const string Method = "textDocument/publishDiagnostics";

    public void Show(DocumentDiagnosis diagnosis) =>
        client.Notify(
            Method,
            json =>
            {
                var document = diagnosis.Document;
                json.WriteStartObject();
                json.WriteString("uri"u8, document.Uri);

                if (document.Version is { } version)
                {
                    json.WriteNumber("version"u8, version);
                }

                json.WriteStartArray("diagnostics"u8);

                foreach (var diagnostic in diagnosis.Problems)
                {
                    Write(json, diagnostic, document.Text);
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }
        );

    public void Clear(DocumentUri uri) =>
        client.Notify(
            Method,
            json =>
            {
                json.WriteStartObject();
                json.WriteString("uri"u8, uri);
                json.WriteStartArray("diagnostics"u8);
                json.WriteEndArray();
                json.WriteEndObject();
            }
        );

    private void Write(Utf8JsonWriter json, DiagnosticInfo diagnostic, DocumentText text)
    {
        var range = RangeOf(diagnostic.Location, text);

        json.WriteStartObject();
        WrittenRange.Write(json, "range"u8, range);
        json.WriteNumber("severity"u8, SeverityOf(diagnostic.Descriptor));
        json.WriteString("code"u8, diagnostic.Descriptor.Id);

        if (diagnostic.Descriptor.HelpLinkUri is { } helpLink)
        {
            json.WriteStartObject("codeDescription"u8);
            json.WriteString("href"u8, helpLink);
            json.WriteEndObject();
        }

        json.WriteString("source"u8, "goodbql"u8);
        json.WriteString("message"u8, diagnostic.Message);
        json.WriteEndObject();
    }

    // The lines of the library end where those of C# do, and LSP has fewer line ends: the characters count.
    private TextRange RangeOf(LocationInfo? location, DocumentText text)
    {
        var place = location?.TextSpan ?? default;

        return text.RangeOf(place.Start, place.Length, encoding);
    }

    private static int SeverityOf(DiagnosticDescriptor descriptor) =>
        descriptor.DefaultSeverity switch
        {
            DiagnosticSeverity.Error => 1,
            DiagnosticSeverity.Warning => 2,
            DiagnosticSeverity.Info => 3,
            _ => 4,
        };
}
