using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Tests.Projects;
using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Feature 039: a newer state cancels the diagnosis that runs, but not two in a row. The diagnosis is held where it
// lists the files of its project, so that each step is taken at a known moment.
public sealed class DiagnosisThreadTests : IDisposable
{
    private readonly SavedFolders _disk = new();
    private readonly ToldDiagnostics _told = new();
    private readonly SemaphoreSlim _entered = new(0);
    private readonly SemaphoreSlim _released = new(0);
    private readonly DiagnosisThread _thread;

    public DiagnosisThreadTests()
    {
        _disk.Projects.Add("/shop");
        _disk.Files["/shop/schema.goql"] = Samples.Schema;

        _disk.OnList = () =>
        {
            _entered.Release();
            _released.Wait(TimeSpan.FromSeconds(30));
        };

        _thread = DiagnosisThread.Start(
            new WorkspaceDiagnosis(
                _disk,
                new AnalysisGuard(_told),
                _told,
                DiskSight.OfEverything()
            ),
            _told
        );
    }

    [Test]
    public async Task A_newer_state_cancels_the_diagnosis_that_runs()
    {
        _thread.Take(Version(1));
        await _entered.WaitAsync();
        _thread.Take(Version(2));
        _released.Release(10);

        await _told.News();

        await Assert.That(string.Join(";", _told.Take())).IsEqualTo("units.goql@2=");
        await Assert.That(_told.Logged).IsEmpty();
    }

    [Test]
    public async Task The_diagnosis_after_a_cancelled_one_is_finished_and_told()
    {
        _thread.Take(Version(1));
        await _entered.WaitAsync();
        _thread.Take(Version(2));
        _released.Release();

        // The second one reads the disk again, for the first never ended.
        await _entered.WaitAsync();
        _thread.Take(Version(3));
        _released.Release(10);
        await _told.News();
        await _told.News();

        await Assert.That(string.Join(";", _told.Take())).IsEqualTo("units.goql@2=;units.goql@3=");
    }

    public void Dispose()
    {
        _thread.Dispose();
        _told.Dispose();
        _entered.Dispose();
        _released.Dispose();
    }

    // The disk may have changed at each, so that each diagnosis of it lists the files again.
    private static WorkspaceState Version(int number)
    {
        var state = WorkspaceState.Empty.With(
            Document.Open(
                DocumentUri.OfFile("/shop/units.goql"),
                DocumentVersion.From(number),
                new DocumentText(Samples.Unit)
            )
        );

        return Enumerable
            .Range(1, number)
            .Aggregate(state, (current, _) => current.WithChangedDisk());
    }
}
