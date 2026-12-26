using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

public sealed class HoverRepositoryTests
{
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

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

            if (project.Diagnostics.Any(x => x.IsError))
            {
                continue;
            }

            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            var database = DatabaseLowering.Lower(
                [.. project.Files.Select(x => x.Schema)],
                RepositoryProjects.Settings.Naming
            );

            created.UnionWith(
                from table in database.Tables
                from column in table.Columns
                where column.Member is not null
                select $"{files[0].Path} {table.Table.Schema}.{table.Table.Name}.{column.Name}"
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
                select $"{files[0].Path} {place.Schema}.{place.Table}.{column}"
            );
        }

        await Assert.That(created.Count).IsGreaterThan(500);
        await Assert.That(string.Join("\n", created.Except(shown))).IsEqualTo(string.Empty);
        await Assert.That(string.Join("\n", shown.Except(created))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Every_declaration_of_every_file_shows_its_text()
    {
        var silent = new List<string>();

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            silent.AddRange(
                from file in project.Files
                where file.Diagnostics.Count == 0
                from name in names.Of(file.Path)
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
                select $"{Path.GetRelativePath(RepositoryProjects.Root, file.Path)}:{name.Location.LineSpan.Start.Line + 1} {name.Kind} {hover?.Name}"
            );
        }

        await Assert.That(string.Join("\n", silent)).IsEqualTo(string.Empty);
    }
}
