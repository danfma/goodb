using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Over every file of the repository: the text is cut at each name that is used, and in its middle, and the name that
/// stood there is among the items. The whole takes minutes, so a sample with a fixed seed is run, and
/// <c>GOODB_ALL_CUTS=1</c> runs all of it.
/// </summary>
/// <remarks>
/// A cut takes away what the file declares after it, which an editor does not do, so a name that is missed is asked again
/// with the rest of the file there. What is missed then is a failure, unless the file does not check as it is: an example
/// that stands alone names entities that nothing declares.
/// </remarks>
public sealed class CompletionRepositoryTests
{
    private const int Seed = 39;
    private const double SampledShare = 0.06;

    [Test]
    public async Task The_name_that_stood_where_the_text_is_cut_is_offered()
    {
        var isWhole = Environment.GetEnvironmentVariable("GOODB_ALL_CUTS") == "1";
        var random = new Random(Seed);
        var cuts = 0;
        var lostWithTheRest = 0;
        var ofBrokenFiles = 0;
        var failures = new List<string>();

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var checkedOnce = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

            foreach (var file in files)
            {
                var isBroken = checkedOnce.Files.Any(x =>
                    x.Path == file.Path && x.Diagnostics.Count > 0
                );

                foreach (var name in names.Of(file.Path).OrderBy(x => x.Location.TextSpan.Start))
                {
                    // The type of 'into' is a record of C#, and an extension is the database's: no file declares either.
                    // In a condition written in quotes the cursor stands in a text, where nothing is offered.
                    if (
                        name.Kind is NameKind.RecordType or NameKind.Extension
                        || IsDeclaration(name, file.Path)
                        || IsInQuotes(file.Text, name.Location.TextSpan.Start)
                        || IsModuleOfType(file, name)
                    )
                    {
                        continue;
                    }

                    var span = name.Location.TextSpan;
                    var written = file.Text.Substring(span.Start, span.Length);

                    // The middle of a qualified name is that of its last part: between the two ':' stands no word.
                    var last = written.LastIndexOf(':') + 1;
                    var middle = span.Start + last + (written.Length - last) / 2;

                    foreach (var cut in new[] { span.Start, middle })
                    {
                        if (random.NextDouble() >= SampledShare && !isWhole)
                        {
                            continue;
                        }

                        cuts++;

                        if (IsOffered(files, checkedOnce, file, cut, file.Text[..cut], written))
                        {
                            continue;
                        }

                        var rest = file.Text[..cut] + file.Text[span.End..];

                        if (IsOffered(files, checkedOnce, file, cut, rest, written))
                        {
                            lostWithTheRest++;
                        }
                        else if (isBroken)
                        {
                            ofBrokenFiles++;
                        }
                        else
                        {
                            var line = name.Location.LineSpan.Start.Line + 1;
                            var path = Path.GetRelativePath(RepositoryProjects.Root, file.Path);
                            failures.Add(
                                $"{name.Kind} {written} {path}:{line} @{cut - span.Start}"
                            );
                        }
                    }
                }
            }
        }

        Console.WriteLine(
            $"cuts: {cuts}; missed only without the rest of the file: {lostWithTheRest}; missed in files that do not check: {ofBrokenFiles}; missed: {failures.Count}"
        );

        await Assert.That(cuts).IsGreaterThan(1000);
        await Assert.That(string.Join("\n", failures)).IsEqualTo(string.Empty);
    }

    private static bool IsInQuotes(string text, int offset)
    {
        var line = text.LastIndexOf('\n', offset) + 1;

        return text[line..offset].Count(x => x == '"') % 2 == 1;
    }

    // The module in front of a type is written only where the name alone does not say which, so what stands where one
    // is cut off is the name alone.
    private static bool IsModuleOfType(ProjectFile file, Name name)
    {
        var end = name.Location.TextSpan.End;

        return name.Kind == NameKind.Module
            && end + 1 < file.Text.Length
            && file.Text[end] == '.'
            && char.IsUpper(file.Text[end + 1]);
    }

    private static bool IsDeclaration(Name name, string path) =>
        name.Declaration is { } declaration
        && declaration.FilePath == path
        && declaration.TextSpan == name.Location.TextSpan;

    // What was last checked holds the other files, and of this one nothing: the items come from the text alone.
    private static bool IsOffered(
        IReadOnlyList<ProjectFile> files,
        CheckedProject project,
        ProjectFile file,
        int cut,
        string text,
        string written
    )
    {
        var others = project with { Files = [.. project.Files.Where(x => x.Path != file.Path)] };

        var question = new CompletionQuestion(
            file.Path,
            text,
            RepositoryProjects.Settings,
            others,
            path => files.FirstOrDefault(x => x.Path == path)?.Text
        );

        return GoodbCompletions
            .At(question, cut)
            .Items.Any(x =>
                x.Label == written
                || x.Label.EndsWith("." + written, StringComparison.Ordinal)
                || written.EndsWith("::" + x.Label, StringComparison.Ordinal)
                // A member of a row is offered with its alias, and a database with what follows it.
                || x.Label.StartsWith(written + ".", StringComparison.Ordinal)
                || x.Label.StartsWith(written + "?.", StringComparison.Ordinal)
                || x.Label.StartsWith(written + "::", StringComparison.Ordinal)
                || x.Label == written + "::"
            );
    }
}
