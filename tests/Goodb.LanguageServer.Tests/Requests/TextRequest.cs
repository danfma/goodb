using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Tests.Requests;

/// <summary>
/// A request of the tests: it answers with the text of the document it is asked about. An answer to <c>"hold"</c> waits
/// to be let go, one to <c>"fail"</c> fails, and one to <c>"thread"</c> says the thread that answers, as <c>mode</c> says.
/// </summary>
internal sealed class TextRequest(bool isOfTypedText = false) : ILanguageRequest, IDisposable
{
    public const string Name = "test/text";

    private readonly SemaphoreSlim _held = new(0);
    private readonly SemaphoreSlim _isHeld = new(0);

    public string Method => Name;

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("testTextProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    )
    {
        var mode = parameters.Property("mode"u8) is { IsText: true } asked ? asked.Text() : null;

        return isOfTypedText
            ? new TypedQuestion(this, document, mode)
            : new Question(this, document, mode);
    }

    /// <summary>Waits until an answer is held.</summary>
    public Task<bool> IsHeld() => _isHeld.WaitAsync(TimeSpan.FromSeconds(30));

    public void LetGo() => _held.Release();

    public void Dispose()
    {
        _held.Dispose();
        _isHeld.Dispose();
    }

    private sealed class TypedQuestion(TextRequest request, DocumentUri document, string? mode)
        : Question(request, document, mode),
            ITypedTextQuestion;

    private class Question(TextRequest request, DocumentUri document, string? mode)
        : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            if (mode == "hold")
            {
                request._isHeld.Release();
                request._held.Wait(TimeSpan.FromSeconds(30));
            }

            if (mode == "fail")
            {
                throw new InvalidOperationException("asked to fail");
            }

            var told = mode == "thread" ? Thread.CurrentThread.Name : source.Document.Text.Content;

            return result => result.WriteStringValue(told);
        }
    }
}
