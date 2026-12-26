using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Tests.Workspaces;

/// <summary>An audience that keeps what it was told, and a log that keeps what was written.</summary>
internal sealed class ToldDiagnostics : IDiagnosticAudience, IServerLog, IDisposable
{
    private readonly List<string> _told = [];
    private readonly SemaphoreSlim _news = new(0);

    public List<string> Logged { get; } = [];

    public void Show(DocumentDiagnosis diagnosis) =>
        Add(
            $"{Path.GetFileName(diagnosis.Document.Uri.Path)}@{(int?)diagnosis.Document.Version}="
                + string.Join(",", diagnosis.Problems.Select(x => x.Descriptor.Id))
        );

    public void Clear(DocumentUri uri) => Add($"{Path.GetFileName(uri.Path)}=cleared");

    public void Write(string message) => Logged.Add(message);

    /// <summary>What was told since this was asked last.</summary>
    public List<string> Take()
    {
        lock (_told)
        {
            var told = _told.ToList();
            _told.Clear();

            return told;
        }
    }

    public Task<bool> News() => _news.WaitAsync(TimeSpan.FromSeconds(30));

    public void Dispose() => _news.Dispose();

    private void Add(string what)
    {
        lock (_told)
        {
            _told.Add(what);
        }

        _news.Release();
    }
}
