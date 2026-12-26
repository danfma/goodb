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

    private WorkspaceDiagnosis NewDiagnosis() => new(_disk, new AnalysisGuard(_told), _told);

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
