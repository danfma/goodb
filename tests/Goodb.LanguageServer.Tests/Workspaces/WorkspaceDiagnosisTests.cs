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
    // Written decomposed on the disk, and composed by the client: one file where the disk takes both for one name.
    private const string Decomposed = "/shop/cafe\u0301/cafe\u0301.goql";

    private const string Composed = "/shop/caf\u00e9/caf\u00e9.goql";

    private const string Entity = "module menu;\nentity Dish {\n  id: Uuid @primary;\n}\n";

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

    // As the build does (ORM530).
    [Test]
    public async Task A_text_that_keeps_a_carriage_return_is_warned_of()
    {
        const string Text =
            "module menu;\r\nentity Dish { id: Uuid @primary; name: String @default(\"a\r\nb\"); }\r\n";

        NewDiagnosis().Run(Opened("/shop/dish.goql", Text), CancellationToken.None);

        await Assert.That(Told()).Contains("dish.goql@1=ORM530");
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

    [Test]
    public async Task A_project_that_failed_without_an_open_document_is_loaded_again()
    {
        _disk.Files["/shop/wrong.goql"] = Samples.Unit.Replace("in Customer", "in Nobody");
        var fails = false;

        _disk.OnList = _ =>
        {
            if (fails)
            {
                throw new InvalidOperationException("no such luck");
            }
        };

        var (diagnosis, state) = Analyzed();
        var closed = state.Without(state.Open[0].Uri);
        diagnosis.Run(closed, CancellationToken.None);
        fails = true;
        diagnosis.Run(closed.WithChangedDisk(), CancellationToken.None);
        fails = false;
        Told();

        diagnosis.Run(closed.WithChangedDisk(), CancellationToken.None);

        await Assert.That(Told()).Contains("wrong.goql@=ORM010");
    }

    [Test]
    public async Task A_document_whose_project_failed_and_is_gone_is_judged_alone()
    {
        _disk.OnList = _ => throw new InvalidOperationException("no such luck");
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/units.goql", Samples.Unit);
        diagnosis.Run(state, CancellationToken.None);
        var failed = Told();
        _disk.Projects.Clear();

        diagnosis.Run(
            state.With(Document("/shop/units.goql", 2, Samples.Unit)),
            CancellationToken.None
        );

        await Assert.That(failed).IsEqualTo("units.goql@1=analysis-failed");
        await Assert.That(Told()).IsEqualTo("units.goql@2=ORM010");
    }

    [Test]
    public async Task A_change_of_one_file_reads_that_file_alone()
    {
        _disk.Files["/shop/other.goql"] = "module other;\n";
        var (diagnosis, state) = Analyzed();

        diagnosis.Run(state.WithChanged([Change("/shop/schema.goql")]), CancellationToken.None);

        await Assert.That(string.Join(",", _disk.FilesRead)).IsEqualTo("/shop/schema.goql");
        await Assert.That(_disk.Listed).IsEmpty();
    }

    [Test]
    [Arguments("/shop/bin/Debug/x.goql")]
    [Arguments("/shop/obj/x.goql")]
    [Arguments("/shop/.git/x.goql")]
    [Arguments("/shop/obj/Debug")]
    [Arguments("/shop/.git/index.lock")]
    [Arguments("/shop/notes.txt")]
    public async Task A_change_of_what_the_build_passes_over_reads_nothing(string path)
    {
        var (diagnosis, state) = Analyzed();
        _disk.Files[path] = "nothing";

        diagnosis.Run(state.WithChanged([Change(path, hasMoved: true)]), CancellationToken.None);

        await Assert.That(_disk.FilesRead).IsEmpty();
        await Assert.That(_disk.Listed).IsEmpty();
    }

    [Test]
    public async Task A_folder_that_comes_reads_the_project_that_it_is_in_alone()
    {
        _disk.Projects.Add("/other");
        _disk.Files["/other/schema.goql"] = Samples.Schema;
        var diagnosis = NewDiagnosis();

        var state = Opened("/shop/units.goql", Samples.Unit)
            .With(Document("/other/units.goql", 1, Samples.Unit));

        diagnosis.Run(state, CancellationToken.None);
        _disk.Listed.Clear();
        _disk.Files["/shop/new/more.goql"] = "module more;\n";

        diagnosis.Run(
            state.WithChanged([Change("/shop/new", hasMoved: true)]),
            CancellationToken.None
        );

        await Assert.That(string.Join(",", _disk.Listed)).IsEqualTo("/shop");
    }

    [Test]
    public async Task A_file_whose_accents_the_client_writes_otherwise_counts_once()
    {
        _disk.IgnoresNormalization = true;
        _disk.Files[Decomposed] = Entity;
        var diagnosis = NewDiagnosis();
        var state = Opened(Composed, Entity);

        diagnosis.Run(state, CancellationToken.None);
        var opened = Told();
        _disk.Files[Decomposed] = Entity + "// saved\n";

        diagnosis.Run(
            state
                .With(Document(Composed, 2, Entity + "// saved\n"))
                .WithChanged([Change(Composed)]),
            CancellationToken.None
        );

        var saved = Told();
        diagnosis.Run(state.Without(DocumentUri.OfFile(Composed)), CancellationToken.None);

        await Assert.That(opened).IsEqualTo("caf\u00e9.goql@1=");
        await Assert.That(saved).IsEqualTo("caf\u00e9.goql@2=");
        await Assert.That(Told()).DoesNotContain("ORM013");
    }

    // Where the two names are two files, they are two declarations.
    [Test]
    public async Task Two_files_that_differ_in_their_accents_alone_are_two()
    {
        _disk.Files[Decomposed] = Entity;
        _disk.Files[Composed] = Entity;

        NewDiagnosis().Run(Opened(Composed, Entity), CancellationToken.None);

        await Assert.That(Told()).Contains("ORM013");
    }

    [Test]
    public async Task A_new_file_with_the_text_of_another_is_its_own()
    {
        const string first = "/shop/sim.goql";
        const string second = "/shop/n\u00e3o.goql";
        _disk.Files[first] = Entity;
        var diagnosis = NewDiagnosis();
        var state = Opened(first, Entity);
        diagnosis.Run(state, CancellationToken.None);
        Told();

        _disk.Files[second] = Entity;
        diagnosis.Run(state.WithChanged([Change(second)]), CancellationToken.None);

        await Assert.That(Told()).Contains("ORM013");
    }

    // The two changes of a rename come in either order.
    [Test]
    [Arguments("/shop/dish.goql", "/shop/Dish.goql")]
    [Arguments("/shop/Dish.goql", "/shop/dish.goql")]
    public async Task A_file_renamed_in_its_case_alone_counts_once(string first, string second)
    {
        const string before = "/shop/dish.goql";
        const string after = "/shop/Dish.goql";
        _disk.IgnoresCase = true;
        _disk.Files[before] = Entity;
        _disk.Files["/shop/other.goql"] = "module menu;\n";
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/other.goql", "module menu;\n");
        diagnosis.Run(state, CancellationToken.None);
        Told();

        _disk.Files.Remove(before);
        _disk.Files[after] = Entity;
        diagnosis.Run(state.WithChanged([Change(first), Change(second)]), CancellationToken.None);

        await Assert.That(Told()).DoesNotContain("ORM013");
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

    // A diagnosis that has looked at the disk, with nothing counted yet.
    private (WorkspaceDiagnosis, WorkspaceState) Analyzed()
    {
        var diagnosis = NewDiagnosis();
        var state = Opened("/shop/units.goql", Samples.Unit);
        diagnosis.Run(state, CancellationToken.None);
        _disk.FilesRead.Clear();
        _disk.Listed.Clear();

        return (diagnosis, state);
    }

    private static DiskChange Change(string path, bool hasMoved = false) =>
        new(DocumentUri.OfFile(path), hasMoved);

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
