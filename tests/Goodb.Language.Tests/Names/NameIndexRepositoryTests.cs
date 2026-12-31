using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

public sealed class NameIndexRepositoryTests
{
    // The words of the language, which are no names.
    private static readonly HashSet<string> Words =
    [
        "module",
        "entity",
        "abstract",
        "scalar",
        "record",
        "trait",
        "alias",
        "extending",
        "function",
        "group",
        "extension",
        "stream",
        "query",
        "mutation",
        "from",
        "in",
        "optional",
        "where",
        "when",
        "let",
        "join",
        "left",
        "on",
        "order",
        "by",
        "ascending",
        "descending",
        "desc",
        "skip",
        "take",
        "pick",
        "per",
        "also",
        "select",
        "distinct",
        "into",
        "with",
        "shared",
        "restrict",
        "commit",
        "insert",
        "update",
        "delete",
        "set",
        "returning",
        "overwrite",
        "matched",
        "else",
        "discard",
        "keep",
        "same",
        "except",
        "if",
        "is",
        "not",
        "null",
        "like",
        "true",
        "false",
        "session",
        "for",
        "no",
        "key",
        "share",
        "of",
        "locked",
        "nowait",
    ];

    [Test]
    public async Task Every_name_of_every_valid_file_is_indexed()
    {
        var missing = new List<string>();
        var validFiles = 0;

        foreach (var (file, names) in ValidFiles())
        {
            validFiles++;
            var indexed = names.Of(file.Path).Select(x => x.Location.TextSpan).ToList();

            missing.AddRange(
                Lexer
                    .Tokenize(file.Text, out _)
                    .Where(x => x.Kind is TokenKind.Identifier or TokenKind.Parameter)
                    .Where(x => !Words.Contains(x.Text))
                    // A token of an annotation spans its '@', which its name does not; and one name, as 'std::now',
                    // may span several tokens.
                    .Where(x =>
                        !indexed.Any(n =>
                            n.End == x.Start + x.Length
                            || (n.Start <= x.Start && x.Start + x.Length <= n.End)
                        )
                    )
                    .Select(x =>
                        $"{Path.GetRelativePath(RepositoryProjects.Root, file.Path)}:{x.Line + 1}:{x.Column + 1} {x.Text}"
                    )
            );
        }

        await Assert.That(validFiles).IsGreaterThan(40);
        await Assert.That(string.Join("\n", missing)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_name_that_points_to_a_declaration_has_its_text()
    {
        var different = new List<string>();

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var texts = files.ToDictionary(x => x.Path, x => x.Text);

            different.AddRange(
                from file in files
                from name in names.Of(file.Path)
                where name.Declaration is not null
                let written = Written(texts, name.Location)
                let declared = Written(texts, name.Declaration!)
                where written != declared
                select $"{file.Path}: '{written}' points to '{declared}'"
            );
        }

        await Assert.That(string.Join("\n", different)).IsEqualTo(string.Empty);
    }

    private static string Written(Dictionary<string, string> texts, LocationInfo location) =>
        texts[location.FilePath].Substring(location.TextSpan.Start, location.TextSpan.Length);

    private static IEnumerable<(ProjectFile File, NameIndex Names)> ValidFiles()
    {
        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var valid = project.Files.Where(x => x.Diagnostics.Count == 0).Select(x => x.Path);

            foreach (var path in valid)
            {
                yield return (files.First(x => x.Path == path), names);
            }
        }
    }
}
