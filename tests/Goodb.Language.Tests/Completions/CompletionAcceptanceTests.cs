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
/// begins, the file is judged again with what it reaches, and no new error there is about the name of the item. A fixed
/// number of items is judged, drawn with a fixed seed, so that the time does not grow with the repository.
/// <c>GOODB_ACCEPTED_SHARE</c> judges every item of that share of the places instead, and 1 is all of them.
/// </summary>
public sealed partial class CompletionAcceptanceTests
{
    private const int Seed = 39;
    private const int JudgedItems = 600;

    // Few of each place, so that the items come from many places.
    private const int ItemsOfPlace = 4;

    // A check of a whole project takes about a second of a processor, so few items are judged both ways.
    private const int JudgedBothWays = 8;
    private const int JudgedBothWaysOfAShare = 400;

    // How many places are asked at a time, until they gave enough items.
    private const int PlacesAtATime = 64;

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

    // What is offered today and refused, one by one: an error of the completions, and not of this test. The one that
    // corrects it takes its lines away. They have no offset, which any change above them in the file would move.
    private static readonly string[] KnownRefusals =
    [
        // json_values.goql, 'order by e.payload["v"] as Decimal': in place of the 'as', at offset 3379.
        .. new[] { "city", "label", "payload", "required_city", "total" }.Select(x =>
            $"ORM655 [Member {x}] tests/Goodb.Providers.ConformanceTests/schema/json_values.goql Two items on one line must be separated by ';' or a new line; put ';' between '{x}' and 'Decimal', or move 'Decimal' to the next line"
        ),
        // roster_meetings.goql, 'else update { o.note = note }': in place of the 'note' of 'o', at offset 5386.
        "ORM592 [Member id] tests/Goodb.Providers.ConformanceTests/schema/roster_meetings.goql Mutation 'save_offers_by_shelf' assigns 'id', a member of the primary key, in 'else update'",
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
        var share = ShareAsked();
        var places = PlacesOfRepository();
        var drawn = RepositoryDraw.Order(places, new Random(Seed));

        var replacements = share is { } asked
            ? ReplacementsAt([.. drawn.Take((int)Math.Ceiling(drawn.Count * asked))], int.MaxValue)
            : Drawn(drawn, JudgedItems);

        // Chosen in order, so that the seed says which, and judged side by side.
        var refused = Partitioner
            .Create(replacements, loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .Select(RefusalsOf)
            .ToList();

        var known = refused.SelectMany(x => x).Where(x => x.IsKnown).ToList();
        var failures = refused.SelectMany(x => x).Where(x => !x.IsKnown).ToList();
        var projects = replacements.Select(x => x.Place.Project).Distinct().Count();

        Console.WriteLine(
            $"items judged: {refused.Count}, of {projects} projects of {places.Count}; refused: {failures.Count}, and as known: {known.Count}; places: {drawn.Count}"
        );

        if (share is null)
        {
            await Assert.That(refused.Count).IsEqualTo(JudgedItems);
            await Assert.That(projects).IsEqualTo(places.Count);
        }

        await Assert.That(refused.Count).IsGreaterThan(0);
        await Assert.That(string.Join("\n", failures.Select(x => x.Text))).IsEqualTo(string.Empty);
    }

    // What lets an item be judged without the whole project. It is asked of the project with the most files, as one of
    // a single file has nothing to leave out.
    [Test]
    public async Task A_file_is_told_with_what_it_reaches_what_the_whole_project_tells_it()
    {
        var count = ShareAsked() is null ? JudgedBothWays : JudgedBothWaysOfAShare;
        var largest = PlacesOfRepository().MaxBy(x => x[0].Project.Files.Count)!;
        var replacements = Drawn(RepositoryDraw.Order([largest], new Random(Seed)), count);

        var differences = Partitioner
            .Create(replacements, loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .Select(DifferenceOf)
            .Where(x => x is not null)
            .ToList();

        // To judge one that reaches the whole project compares nothing.
        var smaller = replacements.Count(x =>
            x.Place.Project.Reach.Of(x.Place.File).Count < x.Place.Project.Files.Count
        );

        Console.WriteLine(
            $"items judged both ways: {replacements.Count}, {smaller} with fewer files; different: {differences.Count}"
        );

        await Assert.That(replacements.Count).IsEqualTo(count);
        await Assert.That(smaller).IsGreaterThan(count / 2);
        await Assert.That(string.Join("\n", differences)).IsEqualTo(string.Empty);
    }

    private static double? ShareAsked() =>
        Environment.GetEnvironmentVariable("GOODB_ACCEPTED_SHARE") is { Length: > 0 } share
            ? double.Parse(share, CultureInfo.InvariantCulture)
            : null;

    // By project, and only those with a file that checks.
    private static List<List<Place>> PlacesOfRepository() =>
        [
            .. RepositoryProjects
                .All()
                .AsParallel()
                .AsOrdered()
                .Select(PlacesIn)
                .Where(x => x.Count > 0),
        ];

    private static List<Place> PlacesIn(IReadOnlyList<ProjectFile> files)
    {
        var names = new NameIndex();
        var checkedOnce = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var project = new JudgedProject(
            files,
            new ProjectReach(files),
            checkedOnce,
            checkedOnce.Diagnostics.Select(x => x.Message).ToHashSet(),
            files.ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal)
        );

        return
        [
            .. files
                .Where(x => IsSound(checkedOnce, x))
                .SelectMany(file =>
                    PlacesOf(file, names).Select(offset => new Place(project, file, offset))
                ),
        ];
    }

    private static List<Replacement> Drawn(IReadOnlyList<Place> places, int count)
    {
        var replacements = new List<Replacement>();

        foreach (var some in places.Chunk(PlacesAtATime))
        {
            replacements.AddRange(ReplacementsAt(some, ItemsOfPlace));

            if (replacements.Count >= count)
            {
                break;
            }
        }

        return [.. replacements.Take(count)];
    }

    private static List<Replacement> ReplacementsAt(IReadOnlyList<Place> places, int itemsOfPlace)
    {
        using var comments = new ThreadLocal<DeclarationComments>(() => new DeclarationComments());

        return
        [
            .. places
                .AsParallel()
                .AsOrdered()
                .SelectMany(x => ReplacementsAt(x, itemsOfPlace, comments.Value!)),
        ];
    }

    private static List<Replacement> ReplacementsAt(
        Place place,
        int itemsOfPlace,
        DeclarationComments comments
    )
    {
        var (project, file, offset) = place;

        // Asking costs more than looking, and most places are of this kind.
        if (HeldWord().IsMatch(file.Text, offset))
        {
            return [];
        }

        var list = GoodbCompletions.At(
            new CompletionQuestion(
                file.Path,
                file.Text,
                RepositoryProjects.Settings,
                project.Checked,
                path => project.Texts.TryGetValue(path, out var content) ? content : null
            )
            {
                Comments = comments,
            },
            offset
        );

        var isClause = list.Word.Length == 0;
        var rest = file.Text[(list.Word.Start + list.Word.Length)..].TrimStart();

        // What stood before one of these is a receiver, a callee, a map with the key of an item, a collection with its
        // types or a row with its shape, which another may not be. And one 'into' is written for what is built.
        var isHeld = isClause
            ? rest.StartsWith("into ", StringComparison.Ordinal)
            : rest is ['.' or '?' or '(' or '[' or ':' or '<' or '{', ..];

        if (isHeld)
        {
            return [];
        }

        var items = list.Items.Where(x => IsJudged(x, isClause)).ToArray();

        // Of its own, so that the places may be asked side by side.
        new Random(Seed + offset).Shuffle(items);

        return
        [
            .. items.Take(itemsOfPlace).Select(item => new Replacement(place, list.Word, item)),
        ];
    }

    private static List<Refusal> RefusalsOf(Replacement replacement)
    {
        var (place, word, item) = replacement;
        var (project, file, offset) = place;
        var isClause = word.Length == 0;
        var written = Written(item, isClause);

        var after = ProjectCheck.Run(
            project.Reach.Of(Changed(replacement)),
            RepositoryProjects.Settings
        );

        var path = Path.GetRelativePath(RepositoryProjects.Root, file.Path);

        return
        [
            .. after
                .Diagnostics.Where(x =>
                    x.IsError
                    && !project.Messages.Contains(x.Message)
                    && x.Location?.FilePath == file.Path
                    && IsThere(x.Location.TextSpan.Start, word.Start, written)
                    && IsAboutTheName(x.Descriptor.Id, x.Message, isClause && item.Label != "into")
                    && !IsEmptyAggregate(x, item, word.Start)
                )
                .Select(x => new Refusal(
                    $"{x.Descriptor.Id} [{item.Kind} {item.Label}] {path}",
                    offset,
                    x.Message
                )),
        ];
    }

    private static string? DifferenceOf(Replacement replacement)
    {
        var (project, file, offset) = replacement.Place;
        var changed = Changed(replacement);

        var alone = Told(project.Reach.Of(changed), file.Path);

        var whole = Told(
            [.. project.Files.Select(x => x.Path == file.Path ? changed : x)],
            file.Path
        );

        return alone == whole
            ? null
            : $"[{replacement.Item.Label}] {Path.GetRelativePath(RepositoryProjects.Root, file.Path)}@{offset}\nwith what it reaches:\n{alone}\nwith the whole project:\n{whole}";
    }

    private static string Told(IReadOnlyList<ProjectFile> files, string path) =>
        string.Join(
            "\n",
            ProjectCheck
                .Run(files, RepositoryProjects.Settings)
                .Diagnostics.Where(x => x.Location?.FilePath == path)
                .Select(x => $"{x.Descriptor.Id} {x.Location!.TextSpan} {x.Message}")
        );

    // The file with the item in place of the word.
    private static ProjectFile Changed(Replacement replacement)
    {
        var (place, word, item) = replacement;
        var text = place.File.Text;

        return place.File with
        {
            Text =
                text[..word.Start]
                + Written(item, word.Length == 0)
                + text[(word.Start + word.Length)..],
        };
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

    // A collection is written with its types between '<' and '>', which nothing fills here.
    private static bool IsJudged(Completion item, bool isClause) =>
        isClause
            ? item.Kind == CompletionKind.Keyword && ClauseOf(item.Label) is not null
            : item.Kind
                is not (CompletionKind.Keyword or CompletionKind.Body or CompletionKind.Collection);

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

    [GeneratedRegex(@"\G\w+\s*[.?(\[:<{]")]
    private static partial Regex HeldWord();

    // The stops of a snippet, with what they hold.
    [GeneratedRegex(@"\$\{\d:([^}]*)\}|\$\d")]
    private static partial Regex Stop();

    /// <summary>A project whose files are judged, with what a check said of it as it is.</summary>
    private sealed record JudgedProject(
        IReadOnlyList<ProjectFile> Files,
        ProjectReach Reach,
        CheckedProject Checked,
        IReadOnlySet<string> Messages,
        IReadOnlyDictionary<string, string> Texts
    );

    /// <summary>An item that is offered at a place and is an error there.</summary>
    private sealed record Refusal(string Item, int Offset, string Message)
    {
        public bool IsKnown => KnownRefusals.Contains($"{Item} {Message}");

        public string Text => $"{Item}@{Offset} {Message}";
    }

    /// <summary>Where the completion is asked.</summary>
    private sealed record Place(JudgedProject Project, ProjectFile File, int Offset);

    /// <summary>An item to be put in place of a word of a file.</summary>
    /// <param name="Place">Where the completion was asked.</param>
    /// <param name="Word">The word that stands there.</param>
    /// <param name="Item">What is put in its place.</param>
    private sealed record Replacement(Place Place, TextSpan Word, Completion Item);
}
