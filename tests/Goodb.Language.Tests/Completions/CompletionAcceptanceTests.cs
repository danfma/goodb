using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Over the files of the repository that check: an item is put in place of a name, of an annotation or where a clause
/// begins, the project is judged again, and no new error there is about the name of the item. The whole takes long, so a
/// sample with a fixed seed is run; <c>GOODB_ACCEPTED_SHARE=1</c> runs all of it, and a share under that of the sample
/// is for a quick look before the CI runs the sample.
/// </summary>
public sealed partial class CompletionAcceptanceTests
{
    private const int Seed = 39;
    private const double SampledShare = 0.003;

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
        // 086: type mismatch when splicing an in-scope value or key into a reference comparison or assignment.
        "ORM634",
        "ORM635",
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
        "is a record, which is no value; write one of its members",
        "is a relationship",
        "is a collection",
        "is a list",
        "is optional",
        // ORM150: the same member is right in braces, as 'returning { t.seen }'.
        "of an optional member could not tell",
        "is not a method",
        "a parameter, a literal or a 'with' binding of that type",
        // As the key of an item of a map, where a function of another type is offered too.
        "cannot be compared with a value of type",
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
        var replacements = RepositoryProjects
            .All()
            .SelectMany(x => ReplacementsIn(x, share, random));

        // Chosen in order, so that the seed says which, and judged side by side, as each is a whole check of a project.
        var refused = Partitioner
            .Create(replacements.ToList(), loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .Select(RefusalsOf)
            .ToList();

        var failures = refused.SelectMany(x => x).ToList();

        Console.WriteLine($"items judged: {refused.Count}; refused: {failures.Count}");

        await Assert.That(refused.Count).IsGreaterThan(share < SampledShare ? 0 : 200);
        await Assert.That(string.Join("\n", failures)).IsEqualTo(string.Empty);
    }

    private static IEnumerable<Replacement> ReplacementsIn(
        IReadOnlyList<ProjectFile> files,
        double share,
        Random random
    )
    {
        var names = new NameIndex();
        var checkedOnce = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
        var before = checkedOnce.Diagnostics.Select(x => x.Message).ToHashSet();
        var texts = files.ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal);
        var comments = new DeclarationComments();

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
                        path => texts.TryGetValue(path, out var content) ? content : null
                    )
                    {
                        Comments = comments,
                    },
                    offset
                );

                var isClause = list.Word.Length == 0;
                var rest = file.Text[(list.Word.Start + list.Word.Length)..].TrimStart();

                // What stood before one of these is a receiver, a callee, a map with the key of an item, a collection
                // with its types or a row with its shape, which another may not be. And one 'into' is written for what
                // is built.
                var isHeld = isClause
                    ? rest.StartsWith("into ", StringComparison.Ordinal)
                    : rest is ['.' or '?' or '(' or '[' or ':' or '<' or '{', ..];

                if (isHeld)
                {
                    continue;
                }

                foreach (var item in list.Items.Where(x => IsJudged(x, isClause, random)))
                {
                    yield return new Replacement(files, before, file, offset, list.Word, item);
                }
            }
        }
    }

    private static List<string> RefusalsOf(Replacement replacement)
    {
        var (files, before, file, offset, word, item) = replacement;
        var isClause = word.Length == 0;
        var written = Written(item, isClause);
        var text = file.Text[..word.Start] + written + file.Text[(word.Start + word.Length)..];

        var after = ProjectCheck.Run(
            files.Select(x => x.Path == file.Path ? x with { Text = text } : x).ToList(),
            RepositoryProjects.Settings
        );

        var path = Path.GetRelativePath(RepositoryProjects.Root, file.Path);

        return
        [
            .. after
                .Diagnostics.Where(x =>
                    x.IsError
                    && !before.Contains(x.Message)
                    && x.Location?.FilePath == file.Path
                    && IsThere(x.Location.TextSpan.Start, word.Start, written)
                    && IsAboutTheName(x.Descriptor.Id, x.Message, isClause && item.Label != "into")
                    && !IsEmptyAggregate(x, item, word.Start)
                )
                .Select(x =>
                    $"{x.Descriptor.Id} [{item.Kind} {item.Label}] {path}@{offset} {x.Message}"
                ),
        ];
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

    // A function as its snippet writes it, so that it is read as one. 'into' follows '}' on the same line, so it adds no
    // line break that would push a following same-line ';' onto the next line.
    private static string Written(Completion item, bool isClause) =>
        isClause
            ? item.Label == "into"
                ? " " + ClauseOf(item.Label)
                : ClauseOf(item.Label) + "\n"
            : item.Snippet is { } snippet
                ? Stop().Replace(snippet, "$1")
                // The option 'where' of a rule is not written without its condition. This one holds for any entity.
                : item is { Kind: CompletionKind.Option, Label: "where" }
                    ? item.Text + "1 == 1"
                    : item.Text;

    private static string? ClauseOf(string keyword) =>
        keyword switch
        {
            "where" => "where 1 == 1",
            "order by" => "order by 1",
            "skip" => "skip 1",
            "take" => "take 1",
            "pick" => "pick 1 per 1",
            "let" => "let zz9 = 1",
            "into" => "into Zz9.Built",
            _ => null,
        };

    private static bool IsThere(int error, int start, string written) =>
        error >= start && error <= start + written.Length;

    // A function is written with no argument yet, which an empty aggregate refuses where its name begins. A wrong
    // argument is told with the same code and, in part, the same words, but over the argument.
    private static bool IsEmptyAggregate(DiagnosticInfo diagnostic, Completion item, int start)
    {
        var name = item.Label;

        if (
            diagnostic.Descriptor.Id != "ORM610"
            || item.Kind != CompletionKind.Function
            || !AggregateFunctions.IsName(name)
            || diagnostic.Location?.TextSpan.Start != start
        )
        {
            return false;
        }

        var said = new[]
        {
            $"'{name}' takes a collection or a query, as in '{name}(c.orders)'",
            $"'{name}' takes a query that selects a Bool condition, as in '{name}(from x in … select …)'",
            $"'{name}' takes a query that selects one value, as in '{name}(from x in … select …)'",
        };

        return said.Contains(diagnostic.Message);
    }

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

    /// <summary>An item to be put in place of a word of a file.</summary>
    /// <param name="Files">The project.</param>
    /// <param name="Before">What the project is told as it is.</param>
    /// <param name="File">The file of the word.</param>
    /// <param name="Offset">Where the completion was asked.</param>
    /// <param name="Word">The word that stands there.</param>
    /// <param name="Item">What is put in its place.</param>
    private sealed record Replacement(
        IReadOnlyList<ProjectFile> Files,
        IReadOnlySet<string> Before,
        ProjectFile File,
        int Offset,
        TextSpan Word,
        Completion Item
    );
}
