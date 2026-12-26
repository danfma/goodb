using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Tests.Projects;
using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Feature 039: which projects there are and what is told of them, over folders that are saved nowhere.
public sealed class WorkspaceDiagnosisTests : IDisposable
{
    private readonly SavedFolders _disk = new();
    private readonly ToldDiagnostics _told = new();

    public WorkspaceDiagnosisTests()
    {
        _disk.Projects.Add("/shop");
        _disk.Files["/shop/schema.goql"] = Samples.Schema;
    }

    public void Dispose() => _told.Dispose();

    [Test]
    public async Task An_open_file_is_judged_with_the_files_of_its_project()
    {
        NewDiagnosis().Run(Opened("/shop/units.goql", Samples.Unit), CancellationToken.None);

        await Assert.That(Told()).IsEqualTo("units.goql@1=");
    }

    [Test]
    public async Task A_file_without_a_project_is_judged_alone()
    {
        NewDiagnosis().Run(Opened("/elsewhere/units.goql", Samples.Unit), CancellationToken.None);

        await Assert.That(Told()).IsEqualTo("units.goql@1=ORM010");
        await Assert.That(_disk.Listed).IsEmpty();
    }

    [Test]
    public async Task The_nearest_project_above_a_file_that_takes_it_holds_it()
    {
        _disk.Projects.Add("/shop/inner");

        // The inner build passes over its own output, and the outer one does not.
        NewDiagnosis()
            .Run(Opened("/shop/inner/bin/units.goql", Samples.Unit), CancellationToken.None);

        await Assert.That(Told()).IsEqualTo("units.goql@1=");
        await Assert.That(string.Join(",", _disk.Listed)).IsEqualTo("/shop");
    }

    [Test]
    public async Task A_diagnosis_that_is_given_up_tells_nothing_and_is_made_again()
    {
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/units.goql", Samples.Unit);

        await Assert
            .That(() => diagnosis.Run(state, new CancellationToken(canceled: true)))
            .Throws<OperationCanceledException>();

        var told = Told();
        diagnosis.Run(state, CancellationToken.None);

        await Assert.That(told).IsEqualTo(string.Empty);
        await Assert.That(Told()).IsEqualTo("units.goql@1=");
    }

    // As a file that another program is writing: its last text counts, or what refers to it would be told falsely.
    [Test]
    public async Task A_file_that_cannot_be_read_keeps_the_text_it_had()
    {
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/units.goql", Samples.Unit);
        diagnosis.Run(state, CancellationToken.None);
        _disk.Unreadable.Add("/shop/schema.goql");

        diagnosis.Run(state.WithChangedDisk(), CancellationToken.None);

        await Assert.That(Told()).IsEqualTo("units.goql@1=");
    }

    [Test]
    public async Task A_project_that_fails_does_not_stop_the_others()
    {
        _disk.Projects.Add("/bad");
        _disk.Files["/bad/schema.goql"] = Samples.Schema;
        _disk.OnList = x =>
        {
            if (x == "/bad")
            {
                throw new InvalidOperationException("no such luck");
            }
        };
        var state = Opened("/shop/units.goql", Samples.Unit)
            .With(Document("/bad/other.goql", 1, "module other;\n"));

        NewDiagnosis().Run(state, CancellationToken.None);

        var told = _told.Take();
        await Assert.That(told).Contains("units.goql@1=");
        await Assert.That(told).Contains("other.goql@1=analysis-failed");
        await Assert.That(string.Join("\n", _told.Logged)).Contains("no such luck");
    }

    [Test]
    public async Task A_project_that_failed_is_loaded_again_by_the_next_diagnosis()
    {
        var fails = true;
        _disk.OnList = _ =>
        {
            if (fails)
            {
                throw new InvalidOperationException("no such luck");
            }
        };
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/units.goql", Samples.Unit);
        diagnosis.Run(state, CancellationToken.None);
        var failed = Told();
        fails = false;

        diagnosis.Run(state, CancellationToken.None);

        await Assert.That(failed).IsEqualTo("units.goql@1=analysis-failed");
        await Assert.That(Told()).IsEqualTo("units.goql@1=");
    }

    // A client may open as GoodbQL what has no name of one, as a file that was never saved.
    [Test]
    public async Task A_document_that_is_not_named_as_a_source_is_judged_alone()
    {
        var unsaved = LanguageServer.Documents.Document.Open(
            DocumentUri.From("untitled:Untitled-1"),
            DocumentVersion.From(1),
            new DocumentText(Samples.Unit)
        );

        NewDiagnosis().Run(WorkspaceState.Empty.With(unsaved), CancellationToken.None);

        await Assert.That(Told()).IsEqualTo("untitled:Untitled-1@1=ORM010");
    }

    private WorkspaceDiagnosis NewDiagnosis() =>
        new(_disk, new AnalysisGuard(_told), _told, DiskSight.OfEverything());

    private string Told() => string.Join(";", _told.Take());

    private static WorkspaceState Opened(string path, string text) =>
        WorkspaceState.Empty.With(Document(path, 1, text));

    private static LanguageServer.Documents.Document Document(
        string path,
        int version,
        string text
    ) =>
        LanguageServer.Documents.Document.Open(
            DocumentUri.OfFile(path),
            DocumentVersion.From(version),
            new DocumentText(text)
        );
}
