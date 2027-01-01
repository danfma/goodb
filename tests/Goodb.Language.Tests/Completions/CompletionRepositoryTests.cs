using System.Collections.Concurrent;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Over every file of the repository: the text is cut at each name that is used, and in its middle, and the name that
/// stood there is among the items. A fixed number of cuts is judged, drawn with a fixed seed, so that the time does not
/// grow with the repository, and <c>GOODB_ALL_CUTS=1</c> judges all of them.
/// </summary>
/// <remarks>
/// A cut takes away what the file declares after it, which an editor does not do, so a name that is missed is asked again
/// with the rest of the file there. What is missed then is a failure, unless the file does not check as it is: an example
/// that stands alone names entities that nothing declares.
/// </remarks>
public sealed class CompletionRepositoryTests
{
    private const int Seed = 39;
    private const int JudgedCuts = 1200;

    [Test]
    public async Task The_name_that_stood_where_the_text_is_cut_is_offered()
    {
        var isWhole = Environment.GetEnvironmentVariable("GOODB_ALL_CUTS") == "1";
        var projects = CheckedRepository.Projects.Select(x => CutsIn(x).ToList()).ToList();
        var drawn = RepositoryDraw.Order(projects, new Random(Seed));
        List<Cut> cuts = isWhole ? [.. drawn] : [.. drawn.Take(JudgedCuts)];

        // Chosen in order, so that the seed says which, and judged side by side: CheckedProject is immutable and each
        // worker keeps its own DeclarationComments so unchanged files are read once per thread.
        using var comments = new ThreadLocal<DeclarationComments>(() => new DeclarationComments());

        var results = Partitioner
            .Create(cuts, loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .Select(cut => Judge(cut, comments.Value!))
            .ToList();

        var lostWithTheRest = results.Count(x => x.Outcome == CutOutcome.LostWithTheRest);
        var ofBrokenFiles = results.Count(x => x.Outcome == CutOutcome.OfBrokenFile);

        var failures = results.Where(x => x.Failure is not null).Select(x => x.Failure!).ToList();

        Console.WriteLine(
            $"cuts: {cuts.Count} of {drawn.Count}; missed only without the rest of the file: {lostWithTheRest}; missed in files that do not check: {ofBrokenFiles}; missed: {failures.Count}"
        );

        await Assert.That(cuts.Count).IsEqualTo(isWhole ? drawn.Count : JudgedCuts);

        // The texts are those of one project.
        await Assert
            .That(cuts.Select(x => x.Texts).Distinct().Count())
            .IsEqualTo(projects.Count(x => x.Count > 0));

        await Assert.That(string.Join("\n", failures)).IsEqualTo(string.Empty);
    }

    private static IEnumerable<Cut> CutsIn(RepositoryProject project)
    {
        var (files, checkedOnce, names) = project;
        var texts = files.ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal);

        foreach (var file in files)
        {
            var isBroken = checkedOnce.Files.Any(x =>
                x.Path == file.Path && x.Diagnostics.Count > 0
            );

            var others = checkedOnce with
            {
                Files = [.. checkedOnce.Files.Where(x => x.Path != file.Path)],
            };

            foreach (var name in names.Of(file.Path).OrderBy(x => x.Location.TextSpan.Start))
            {
                // The type of 'into' is a record of C#, and an extension is the database's: no file declares either.
                // In a condition written in quotes the cursor stands in a text, where nothing is offered.
                if (
                    name.Kind is NameKind.RecordType or NameKind.Extension
                    || IsDeclaration(name, file.Path)
                    || IsInQuotes(file.Text, name.Location.TextSpan.Start)
                    || IsModuleOfType(file, name)
                    || IsConditionOfAnArgument(name, file.Text)
                )
                {
                    continue;
                }

                var span = name.Location.TextSpan;
                var written = file.Text.Substring(span.Start, span.Length);

                // The middle of a qualified name is that of its last part: between the two ':' stands no word.
                var last = written.LastIndexOf(':') + 1;
                var middle = span.Start + last + (written.Length - last) / 2;

                foreach (var offset in new[] { span.Start, middle })
                {
                    yield return new Cut(
                        texts,
                        others,
                        file,
                        isBroken,
                        name.Kind,
                        span,
                        offset,
                        written,
                        name.Location.LineSpan.Start.Line + 1
                    );
                }
            }
        }
    }

    private static CutResult Judge(Cut cut, DeclarationComments comments)
    {
        if (
            IsOffered(
                cut.Texts,
                cut.Others,
                cut.File,
                cut.Offset,
                cut.File.Text[..cut.Offset],
                cut.Written,
                comments
            )
        )
        {
            return new CutResult(CutOutcome.Offered, Failure: null);
        }

        var rest = cut.File.Text[..cut.Offset] + cut.File.Text[cut.Span.End..];

        if (IsOffered(cut.Texts, cut.Others, cut.File, cut.Offset, rest, cut.Written, comments))
        {
            return new CutResult(CutOutcome.LostWithTheRest, Failure: null);
        }

        if (cut.IsBroken)
        {
            return new CutResult(CutOutcome.OfBrokenFile, Failure: null);
        }

        var path = RepositoryProjects.NameOf(cut.File.Path);

        return new CutResult(
            CutOutcome.Missed,
            $"{cut.Kind} {cut.Written} {path}:{cut.Line} @{cut.Offset - cut.Span.Start}"
        );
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

    // An argument is offered what gives its type (105), and not what a choice there has as its condition:
    // 'ends_with(x, ends_with(a, b) ? a : b)'.
    private static bool IsConditionOfAnArgument(Name name, string text)
    {
        var span = name.Location.TextSpan;

        if (
            name.Kind != NameKind.Function
            || !text[..span.Start].TrimEnd().EndsWith(',')
            || text[span.End] != '('
        )
        {
            return false;
        }

        var end = span.End;
        var depth = 0;

        do
        {
            depth += text[end] switch
            {
                '(' => 1,
                ')' => -1,
                _ => 0,
            };

            end++;
        } while (depth > 0 && end < text.Length);

        return text[end..].TrimStart().StartsWith("? ", StringComparison.Ordinal);
    }

    private static bool IsDeclaration(Name name, string path) =>
        name.Declaration is { } declaration
        && declaration.FilePath == path
        && declaration.TextSpan == name.Location.TextSpan;

    // What was last checked holds the other files, and of this one nothing: the items come from the text alone.
    private static bool IsOffered(
        IReadOnlyDictionary<string, string> texts,
        CheckedProject others,
        ProjectFile file,
        int cut,
        string text,
        string written,
        DeclarationComments comments
    )
    {
        var question = new CompletionQuestion(
            file.Path,
            text,
            RepositoryProjects.Settings,
            others,
            path => texts.TryGetValue(path, out var content) ? content : null
        )
        {
            Comments = comments,
        };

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

    private enum CutOutcome
    {
        Offered,
        LostWithTheRest,
        OfBrokenFile,
        Missed,
    }

    private sealed record Cut(
        IReadOnlyDictionary<string, string> Texts,
        CheckedProject Others,
        ProjectFile File,
        bool IsBroken,
        NameKind Kind,
        TextSpan Span,
        int Offset,
        string Written,
        int Line
    );

    private readonly record struct CutResult(CutOutcome Outcome, string? Failure);
}
