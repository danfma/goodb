using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// Over a fixed number of files of the repository, drawn with a fixed seed, each with what it reaches, so that the time
/// does not grow with the repository. <c>GOODB_ALL_CUTS=1</c> judges every file.
/// </summary>
public sealed class HoverRepositoryTests
{
    private const int Seed = 39;
    private const int JudgedFiles = 48;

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

        foreach (var (judged, files, whole) in Drawn())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

            if (project.Diagnostics.Any(x => x.IsError))
            {
                // The project is right as a whole, so what is missing is a file that the reach left out.
                if (!whole.Diagnostics.Any(x => x.IsError))
                {
                    lost.Add(RelativePath(judged));
                }

                continue;
            }

            count++;
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            var database = DatabaseLowering.Lower(
                [.. project.Files.Select(x => x.Schema)],
                RepositoryProjects.Settings.Naming
            );

            created.UnionWith(
                from table in database.Tables
                from column in table.Columns
                where column.Member is not null
                select $"{judged.Path} {table.Table.Schema}.{table.Table.Name}.{column.Name}"
            );

            shown.UnionWith(
                from file in files
                from name in names.Of(file.Path)
                where name.Kind == NameKind.Member && name.Location == name.Declaration
                let hover = Hovering.Of(
                    project,
                    names,
                    name,
                    x => texts[x],
                    RepositoryProjects.Settings.Naming
                )!
                from place in hover.Places
                from column in place.Columns
                select $"{judged.Path} {place.Schema}.{place.Table}.{column}"
            );
        }

        Console.WriteLine($"files judged: {count}; columns: {created.Count}");

        await Assert.That(string.Join("\n", lost)).IsEqualTo(string.Empty);
        await Assert.That(count).IsGreaterThanOrEqualTo(JudgedFiles / 2);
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

        foreach (var (judged, files, whole) in Drawn())
        {
            if (DiagnosticsOf(judged, whole) > 0)
            {
                continue;
            }

            count++;
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            if (DiagnosticsOf(judged, project) > 0)
            {
                lost.Add(RelativePath(judged));
            }

            silent.AddRange(
                from name in names.Of(judged.Path)
                where name.Location == name.Declaration && Written.Contains(name.Kind)
                let hover = Hovering.Of(
                    project,
                    names,
                    name,
                    x => texts[x],
                    RepositoryProjects.Settings.Naming
                )
                where
                    hover?.Declaration?.Contains(hover.Name, StringComparison.Ordinal) != true
                    || (Typed.Contains(name.Kind) && hover.Type is null)
                    || (name.Kind is NameKind.Query or NameKind.Mutation && hover.Signature is null)
                select $"{RelativePath(judged)}:{name.Location.LineSpan.Start.Line + 1} {name.Kind} {hover?.Name}"
            );
        }

        Console.WriteLine($"files judged: {count}");

        await Assert.That(string.Join("\n", lost)).IsEqualTo(string.Empty);
        await Assert.That(count).IsGreaterThanOrEqualTo(JudgedFiles / 2);
        await Assert.That(string.Join("\n", silent)).IsEqualTo(string.Empty);
    }

    private static int DiagnosticsOf(ProjectFile file, CheckedProject project) =>
        project.Files.Single(x => x.Path == file.Path).Diagnostics.Count;

    private static string RelativePath(ProjectFile file) =>
        Path.GetRelativePath(RepositoryProjects.Root, file.Path);

    // Each with the check of its whole project, which is made once, when a file of it is first drawn: it says whether
    // an error is of the file or of what the reach left out.
    private static IEnumerable<(
        ProjectFile Judged,
        IReadOnlyList<ProjectFile> Files,
        CheckedProject Whole
    )> Drawn()
    {
        var isWhole = Environment.GetEnvironmentVariable("GOODB_ALL_CUTS") == "1";

        var projects = RepositoryProjects
            .All()
            .Select(files =>
            {
                var reach = new ProjectReach(files);

                var whole = new Lazy<CheckedProject>(() =>
                    ProjectCheck.Run(files, RepositoryProjects.Settings)
                );

                return files.Select(x => (Judged: x, Reach: reach, Whole: whole)).ToList();
            });

        var drawn = RepositoryDraw.Order(projects, new Random(Seed));

        return drawn
            .Take(isWhole ? drawn.Count : JudgedFiles)
            .Select(x => (x.Judged, x.Reach.Of(x.Judged), x.Whole.Value));
    }
}
