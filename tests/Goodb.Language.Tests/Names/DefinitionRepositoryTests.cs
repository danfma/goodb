using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

public sealed class DefinitionRepositoryTests
{
    // What a file of the project declares, so that a valid file never has one of them without its declaration.
    private static readonly HashSet<NameKind> Declared =
    [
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
        NameKind.LambdaParameter,
        NameKind.LambdaValue,
        NameKind.DatabaseFunction,
        NameKind.Module,
        NameKind.SessionValue,
    ];

    [Test]
    public async Task Every_name_of_what_a_file_declares_points_to_its_declaration()
    {
        var lost = new List<string>();

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            lost.AddRange(
                from file in project.Files
                where file.Diagnostics.Count == 0
                from name in names.Of(file.Path)
                where Declared.Contains(name.Kind) && name.Declaration is null
                select Told(texts, name)
            );
        }

        await Assert.That(string.Join("\n", lost)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_declaration_points_to_itself()
    {
        var astray = new List<string>();
        var followed = 0;

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            foreach (var name in files.SelectMany(x => names.Of(x.Path)))
            {
                if (name.Declaration is not { } declaration)
                {
                    continue;
                }

                followed++;

                var there = names
                    .Of(declaration.FilePath)
                    .FirstOrDefault(x => x.Location == declaration);

                if (there?.Declaration != declaration)
                {
                    astray.Add(Told(texts, name));
                }
            }
        }

        await Assert.That(followed).IsGreaterThan(1000);
        await Assert.That(string.Join("\n", astray)).IsEqualTo(string.Empty);
    }

    private static string Told(Dictionary<string, string> texts, Name name)
    {
        var location = name.Location;

        var written = texts[location.FilePath]
            .Substring(location.TextSpan.Start, location.TextSpan.Length);

        var line = location.LineSpan.Start.Line + 1;

        return $"{Path.GetRelativePath(RepositoryProjects.Root, location.FilePath)}:{line} {name.Kind} {written}";
    }
}
