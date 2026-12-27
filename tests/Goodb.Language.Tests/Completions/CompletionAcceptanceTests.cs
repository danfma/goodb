using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Over the files of the repository that check: an item is put in place of a name, of an annotation or where a clause
/// begins, the project is judged again, and no new error there is about the name of the item. The whole takes long, so a
/// sample with a fixed seed is run, and <c>GOODB_ACCEPTED_SHARE=1</c> runs all of it.
/// </summary>
public sealed partial class CompletionAcceptanceTests
{
    private const int Seed = 39;
    private const double SampledShare = 0.005;

    // What follows from where an item is spliced into a text that was written for another, and not from its name: the
    // arguments that are not written yet, the type of its value, what an insert of another entity needs.
    private static readonly string[] NotAboutTheName =
    [
        "ORM026",
        "ORM028",
        "ORM044",
        "ORM049",
        "ORM058",
        "ORM061",
        "ORM109",
        "ORM118",
        "ORM373",
    ];

    private static readonly string[] AboutHowItIsUsed =
    [
        "expected '",
        "expected an argument value",
        "takes one argument",
        "takes a parameter of type",
        "is held by",
        "is not a condition",
        "is a row",
        "is a relationship",
        "is a collection",
        "is a list",
        "is optional",
        "is not a method",
        "a parameter, a literal or a 'with' binding of that type",
    ];

    [Test]
    public async Task What_is_offered_is_accepted()
    {
        var share = double.Parse(
            Environment.GetEnvironmentVariable("GOODB_ACCEPTED_SHARE")
                ?? SampledShare.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture
        );

        var random = new Random(Seed);
        var checks = 0;
        var failures = new List<string>();

        foreach (var files in RepositoryProjects.All())
        {
            var names = new NameIndex();
            var checkedOnce = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
            var before = checkedOnce.Diagnostics.Select(x => x.Message).ToHashSet();

            foreach (var file in files.Where(x => IsSound(checkedOnce, x)))
            {
                foreach (var offset in PlacesOf(file, names))
                {
                    if (random.NextDouble() >= share)
                    {
                        continue;
                    }

                    var list = GoodbCompletions.At(
                        new CompletionQuestion(
                            file.Path,
                            file.Text,
                            RepositoryProjects.Settings,
                            checkedOnce,
                            path => files.FirstOrDefault(x => x.Path == path)?.Text
                        ),
                        offset
                    );

                    var isClause = list.Word.Length == 0;

                    foreach (var item in list.Items.Where(x => IsJudged(x, isClause, random)))
                    {
                        var written = Written(item, isClause);
                        var end = list.Word.Start + list.Word.Length;

                        // What stood before one of these is a receiver, a callee, a collection with its types or a row
                        // with its shape, which another may not be.
                        if (
                            !isClause
                            && file.Text[end..].TrimStart(' ')
                                is ['.' or '?' or '(' or ':' or '<' or '{', ..]
                        )
                        {
                            break;
                        }

                        // One 'into' is written for what is built.
                        if (
                            isClause
                            && file.Text[end..]
                                .TrimStart()
                                .StartsWith("into ", StringComparison.Ordinal)
                        )
                        {
                            continue;
                        }

                        checks++;
                        var text = file.Text[..list.Word.Start] + written + file.Text[end..];

                        var after = ProjectCheck.Run(
                            files
                                .Select(x => x.Path == file.Path ? x with { Text = text } : x)
                                .ToList(),
                            RepositoryProjects.Settings
                        );

                        failures.AddRange(
                            after
                                .Diagnostics.Where(x =>
                                    x.IsError
                                    && !before.Contains(x.Message)
                                    && x.Location?.FilePath == file.Path
                                    && IsThere(x.Location.TextSpan.Start, list.Word.Start, written)
                                    && IsAboutTheName(
                                        x.Descriptor.Id,
                                        x.Message,
                                        isClause && item.Label != "into"
                                    )
                                )
                                .Select(x =>
                                    $"{x.Descriptor.Id} [{item.Kind} {item.Label}] "
                                    + $"{Path.GetRelativePath(RepositoryProjects.Root, file.Path)}@{offset} {x.Message}"
                                )
                        );
                    }
                }
            }
        }

        Console.WriteLine($"items judged: {checks}; refused: {failures.Count}");

        await Assert.That(checks).IsGreaterThan(200);
        await Assert.That(string.Join("\n", failures)).IsEqualTo(string.Empty);
    }

    private static bool IsSound(CheckedProject project, ProjectFile file) =>
        project.Diagnostics.All(x => x.Location?.FilePath != file.Path);

    // Where a name stands, an annotation is written, a clause begins, or an object of a shape ends.
    private static IEnumerable<int> PlacesOf(ProjectFile file, NameIndex names) =>
        names
            .Of(file.Path)
            .Select(x => x.Location.TextSpan.Start)
            .Concat(Annotation().Matches(file.Text).Select(x => x.Index + 1))
            .Concat(Clause().Matches(file.Text).Select(x => x.Index))
            .Concat(Closed().Matches(file.Text).Select(x => x.Index))
            .OrderBy(x => x);

    // A collection is written with its types between '<' and '>', which nothing fills here. Of the others, one in four.
    private static bool IsJudged(Completion item, bool isClause, Random random) =>
        isClause
            ? item.Kind == CompletionKind.Keyword && ClauseOf(item.Label) is not null
            : item.Kind
                is not (CompletionKind.Keyword or CompletionKind.Body or CompletionKind.Collection)
                && random.Next(4) == 0;

    // A function as its snippet writes it, so that it is read as one.
    private static string Written(Completion item, bool isClause) =>
        isClause ? ClauseOf(item.Label) + "\n"
        : item.Snippet is { } snippet ? Stop().Replace(snippet, "$1")
        : item.Text;

    private static string? ClauseOf(string keyword) =>
        keyword switch
        {
            "where" => "where 1 == 1",
            "order by" => "order by 1",
            "skip" => "skip 1",
            "take" => "take 1",
            "let" => "let zz9 = 1",
            "into" => "into Zz9.Built",
            _ => null,
        };

    private static bool IsThere(int error, int start, string written) =>
        error >= start && error <= start + written.Length;

    // Where a clause is put, what is wrong is that it comes out of order.
    private static bool IsAboutTheName(string code, string message, bool isClause) =>
        isClause
            ? message.Contains('→', StringComparison.Ordinal)
            : !NotAboutTheName.Contains(code)
                && !AboutHowItIsUsed.Any(x => message.Contains(x, StringComparison.Ordinal));

    [GeneratedRegex(@"(?<=^|\s)@\w")]
    private static partial Regex Annotation();

    [GeneratedRegex(@"(?m)^(?=[ \t]+(where|order by|skip|take|let|select)\b)")]
    private static partial Regex Clause();

    [GeneratedRegex(@"(?<=\})")]
    private static partial Regex Closed();

    // The stops of a snippet, with what they hold.
    [GeneratedRegex(@"\$\{\d:([^}]*)\}|\$\d")]
    private static partial Regex Stop();
}
