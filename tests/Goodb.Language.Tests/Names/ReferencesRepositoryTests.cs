using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>References over every file of the repository (039).</summary>
public sealed class ReferencesRepositoryTests
{
    // What the language has, and no file declares.
    private static readonly HashSet<NameKind> OfTheLanguage =
    [
        NameKind.ValueType,
        NameKind.CollectionType,
        NameKind.CollectionOption,
        NameKind.BuiltinMember,
        NameKind.Method,
        NameKind.Function,
        NameKind.AggregateFunction,
        NameKind.Database,
        NameKind.Annotation,
        NameKind.Rule,
        NameKind.ArgumentName,
        NameKind.RecordType,
    ];

    [Test]
    public async Task Any_use_gives_the_list_of_its_declaration_and_every_name_is_in_a_list()
    {
        var problems = new List<string>();
        var asked = 0;

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var paths = files.Select(x => x.Path).OrderBy(x => x, StringComparer.Ordinal).ToList();

            var byMeaning = paths.SelectMany(names.Of).ToLookup(x => MeaningOf(names, x));
            var lists = new Dictionary<LocationInfo, IReadOnlyList<Name>>();

            foreach (var file in project.Files.Where(x => x.Diagnostics.Count == 0))
            {
                var checkedDirect = false;

                foreach (var name in names.Of(file.Path))
                {
                    var uses = name.Declaration is null
                        ? Array.Empty<Name>()
                        : [.. byMeaning[MeaningOf(names, name)]];

                    var told =
                        $"{Path.GetRelativePath(RepositoryProjects.Root, file.Path)}:"
                        + $"{name.Location.LineSpan.Start.Line + 1} {name.Kind} {names.Written(name)}";

                    if (name.Declaration is not { } declaration)
                    {
                        if (!OfTheLanguage.Contains(name.Kind))
                        {
                            problems.Add($"no declaration: {told}");
                        }

                        continue;
                    }

                    asked++;

                    if (!checkedDirect)
                    {
                        checkedDirect = true;

                        if (
                            !NameReferences
                                .Find(names, paths, name, withDeclarations: true)
                                .SequenceEqual(uses)
                        )
                        {
                            problems.Add($"Find differs: {told}");
                        }
                    }

                    if (!uses.Contains(name))
                    {
                        problems.Add($"in no list: {told}");
                    }

                    if (!lists.TryGetValue(declaration, out var ofDeclaration))
                    {
                        var declared = names.At(declaration.FilePath, declaration.TextSpan.Start)!;
                        ofDeclaration = [.. byMeaning[MeaningOf(names, declared)]];
                        lists.Add(declaration, ofDeclaration);
                    }

                    if (!uses.SequenceEqual(ofDeclaration))
                    {
                        problems.Add($"not the list of the declaration: {told}");
                    }

                    // A module is declared by every file of it.
                    if (
                        uses.Any(x =>
                            name.Kind == NameKind.Module
                                ? x.Kind != NameKind.Module
                                    || names.Written(x) != names.Written(name)
                                : x.Declaration != declaration
                        )
                    )
                    {
                        problems.Add($"goes elsewhere: {told}");
                    }
                }
            }
        }

        await Assert.That(asked).IsGreaterThan(1000);
        await Assert.That(string.Join("\n", problems.Take(40))).IsEqualTo(string.Empty);
    }

    private static (LocationInfo? Declaration, string? Module) MeaningOf(
        NameIndex names,
        Name name
    ) => name.Kind == NameKind.Module ? (null, names.Written(name)) : (name.Declaration, null);
}
