using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// Over a fixed number of files of the repository, drawn with a fixed seed, each with what it reaches, so that the time
/// does not grow with the repository. <c>GOODB_ALL_CUTS=1</c> judges every file, with each project checked once and whole.
/// </summary>
public sealed class HoverRepositoryTests
{
    private const int Seed = 39;
    private const int DrawnFiles = 48;

    // Checked once for the two tests, which only read what the check says.
    private static readonly Lazy<IReadOnlyList<JudgedFiles>> Drawn = new(Draw);

    // What a parser says the text of. A lambda parameter and a member of a result are declared by their names alone.
    private static readonly HashSet<NameKind> Written =
    [
        NameKind.Module,
        NameKind.Group,
        NameKind.Query,
        NameKind.Mutation,
        NameKind.Entity,
        NameKind.Trait,
        NameKind.Scalar,
        NameKind.Alias,
        NameKind.Member,
        NameKind.Parameter,
        NameKind.Let,
        NameKind.Binding,
        NameKind.RowAlias,
        NameKind.DatabaseFunction,
    ];

    private static readonly HashSet<NameKind> Typed =
    [
        NameKind.Parameter,
        NameKind.Let,
        NameKind.Binding,
        NameKind.RowAlias,
    ];

    // The tables are those that DDL is rendered from, in the schema snapshot as in a binding.
    [Test]
    public async Task The_hover_of_every_member_names_the_columns_that_the_ddl_creates()
    {
        var shown = new SortedSet<string>(StringComparer.Ordinal);
        var created = new SortedSet<string>(StringComparer.Ordinal);
        var lost = new List<string>();
        var count = 0;

        foreach (var (judged, files, told, names, whole) in Drawn.Value)
        {
            if (told.Diagnostics.Any(x => x.IsError))
            {
                // Only an example that stands alone may be wrong. A project is right as a whole, so what is missing is
                // a file that the reach left out.
                if (whole.Files.Count > 1 || !whole.Checked.Diagnostics.Any(x => x.IsError))
                {
                    lost.AddRange(judged.Select(x => RepositoryProjects.NameOf(x.Path)));
                }

                continue;
            }

            count += judged.Count;
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            var database = DatabaseLowering.Lower(
                [.. told.Files.Select(x => x.Schema)],
                RepositoryProjects.Settings.Naming
            );

            created.UnionWith(
                from table in database.Tables
                from column in table.Columns
                where column.Member is not null
                select $"{judged[0].Path} {table.Table.Schema}.{table.Table.Name}.{column.Name}"
            );

            shown.UnionWith(
                from file in files
                from name in names.Of(file.Path)
                where name.Kind == NameKind.Member && name.Location == name.Declaration
                let hover = Hovering.Of(
                    told,
                    names,
                    name,
                    x => texts[x],
                    RepositoryProjects.Settings.Naming
                )!
                from place in hover.Places
                from column in place.Columns
                select $"{judged[0].Path} {place.Schema}.{place.Table}.{column}"
            );
        }

        Console.WriteLine($"files judged: {count}; columns: {created.Count}");

        await Assert.That(string.Join("\n", lost)).IsEqualTo(string.Empty);
        await AssertEveryProjectIsDrawn();
        await Assert.That(count).IsGreaterThanOrEqualTo(FewestJudged());
        await Assert.That(created.Count).IsGreaterThan(500);
        await Assert.That(string.Join("\n", created.Except(shown))).IsEqualTo(string.Empty);
        await Assert.That(string.Join("\n", shown.Except(created))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Every_declaration_of_every_file_shows_its_text()
    {
        var silent = new List<string>();
        var lost = new List<string>();
        var count = 0;

        foreach (var (judged, files, told, names, whole) in Drawn.Value)
        {
            var sound = judged.Where(x => !HasDiagnostics(x, whole.Checked)).ToList();
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            count += sound.Count;

            lost.AddRange(
                sound
                    .Where(x => HasDiagnostics(x, told))
                    .Select(x => RepositoryProjects.NameOf(x.Path))
            );

            silent.AddRange(
                from file in sound
                from name in names.Of(file.Path)
                where name.Location == name.Declaration && Written.Contains(name.Kind)
                let hover = Hovering.Of(
                    told,
                    names,
                    name,
                    x => texts[x],
                    RepositoryProjects.Settings.Naming
                )
                where
                    hover?.Declaration?.Contains(hover.Name, StringComparison.Ordinal) != true
                    || (Typed.Contains(name.Kind) && hover.Type is null)
                    || (name.Kind is NameKind.Query or NameKind.Mutation && hover.Signature is null)
                select $"{RepositoryProjects.NameOf(file.Path)}:{name.Location.LineSpan.Start.Line + 1} {name.Kind} {hover?.Name}"
            );
        }

        Console.WriteLine($"files judged: {count}");

        await Assert.That(string.Join("\n", lost)).IsEqualTo(string.Empty);
        await AssertEveryProjectIsDrawn();
        await Assert.That(count).IsGreaterThanOrEqualTo(FewestJudged());
        await Assert.That(string.Join("\n", silent)).IsEqualTo(string.Empty);
    }

    private static bool HasDiagnostics(ProjectFile file, CheckedProject project) =>
        project.Files.Single(x => x.Path == file.Path).Diagnostics.Count > 0;

    private static bool IsWhole() => Environment.GetEnvironmentVariable("GOODB_ALL_CUTS") == "1";

    private static IReadOnlyList<JudgedFiles> Draw()
    {
        if (IsWhole())
        {
            return
            [
                .. CheckedRepository.Projects.Select(x => new JudgedFiles(
                    x.Files,
                    x.Files,
                    x.Checked,
                    x.Names,
                    x
                )),
            ];
        }

        var projects = CheckedRepository.Projects.Select(project =>
        {
            var reach = new ProjectReach(project.Files);

            return project.Files.Select(file => (project, file, reach)).ToList();
        });

        return
        [
            .. RepositoryDraw
                .Order(projects, new Random(Seed))
                .Take(DrawnFiles)
                .Select(x => WithItsReach(x.project, x.file, x.reach)),
        ];
    }

    private static JudgedFiles WithItsReach(
        RepositoryProject project,
        ProjectFile file,
        ProjectReach reach
    )
    {
        var files = reach.Of(file);
        var names = new NameIndex();
        var alone = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        return new JudgedFiles([file], files, alone, names, project);
    }

    // A project of which nothing is drawn would be judged by nobody.
    private static async Task AssertEveryProjectIsDrawn() =>
        await Assert
            .That(Drawn.Value.Select(x => x.Project).Distinct().Count())
            .IsEqualTo(CheckedRepository.Projects.Count);

    // A file with an error in the repository, as an example that stands alone, is drawn and not judged.
    private static int FewestJudged() => Drawn.Value.Sum(x => x.Judged.Count) / 2;

    /// <summary>Files to be judged, and what a check says of them with the files that it was given.</summary>
    /// <param name="Judged">The file that was drawn, or every one of the project.</param>
    /// <param name="Files">The files that were checked: what the one reaches, or the project.</param>
    /// <param name="Checked">What the check says.</param>
    /// <param name="Names">The names of the files.</param>
    /// <param name="Project">
    /// The whole project, whose check says whether an error is of the file or of what the reach left out.
    /// </param>
    private sealed record JudgedFiles(
        IReadOnlyList<ProjectFile> Judged,
        IReadOnlyList<ProjectFile> Files,
        CheckedProject Checked,
        NameIndex Names,
        RepositoryProject Project
    );
}
