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

    // How many members a path to a source is followed for, after the reference that is judged.
    private const int MostSteps = 3;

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
        // What follows a '.' is offered whatever the argument takes. It was so before #423, whose schema only moved the
        // draw to this place.
        "ORM065 [Property time] tests/Goodb.Providers.ConformanceTests/schema/passes.goql 'datetime' takes a Date as its first argument, not a Time",
        // A view calls no function with a body (103), and its query is offered them. It was so before 121, whose schemas
        // only moved the draw to this place.
        "ORM374 [Function store.midnight] tests/Goodb.Providers.ConformanceTests/schema/nested_lets_before_from.goql 'store.midnight' is not called in view 'Portion': its body is written in GoodbQL, and a change of it would change the view with no migration that says so; write the expression in the view",
        // The row of a query around is offered where a 'select' begins, as 'o.id' begins with it, and alone it is refused. It was
        // so before #439, whose schema only moved the draw to this place.
        "ORM024 [Row o] tests/Goodb.Providers.ConformanceTests/schema/nested_lets.goql Member 'o' is read through its alias; write 'i.o'",
    ];

    private static readonly string[] AboutHowItIsUsed =
    [
        "expected '",
        "expected an argument value",
        "takes one argument",
        "takes a parameter of type",
        "is held by",
        "is not a condition",
        // ORM132: in a check, where the same member begins a comparison.
        "not a condition; compare it with",
        "is a row",
        "is a record, which is no value; write one of its members",
        // ORM687: a query of a source selects 'r.holder.id', which begins with the reference that is offered.
        "is the key of a reference; select a part of it",
        // ORM687: the shape already has the member that is offered, 'select { p.id; h.id }'.
        "two members have the name",
        "is a relationship",
        "is a collection",
        "is a list",
        "is optional",
        // ORM065: 'take size' is right with the 'when size' that follows it.
        "a page has no missing bound",
        // ORM150: the same member is right in braces, as 'returning { t.seen }'.
        "of an optional member could not tell",
        "is not a method",
        "a parameter, a literal or a 'with' binding of that type",
        // ORM065: an instant is offered where a date or a time is taken, as it begins '(at in zone tz).date', and so is the
        // local one, which begins 'local.date' (109).
        "argument, not a DateTime; write '(",
        "argument, not a LocalDateTime; write '.",
        // As the key of an item of a map, where a function of another type is offered too.
        "cannot be compared with a value of type",
    ];

    // Where each of KnownRefusals is, so that the same refusal at another place is seen: these hold, and not an
    // offset that a comment there says. Those of a line that is taken away go with it.
    private static readonly KnownPlace[] KnownPlaces =
    [
        new(
            "tests/Goodb.Providers.ConformanceTests/schema/passes.goql",
            "again = datetime((p.near in zone tz).date, (p.near in zone tz).time, tz)",
            "time"
        ),
        new(
            "tests/Goodb.Providers.ConformanceTests/schema/nested_lets_before_from.goql",
            "select { i.id; total; rest = total - i.id }",
            "store.midnight"
        ),
        new(
            "tests/Goodb.Providers.ConformanceTests/schema/nested_lets.goql",
            "select { o.id; rows = (from i in o.items let n = next_number() select { i.id; n }) }",
            "o"
        )
        {
            Times = 2,
        },
    ];

    [Test]
    public async Task What_is_offered_is_accepted()
    {
        var share = ShareAsked();
        var places = PlacesOfRepository();
        var drawn = RepositoryDraw.Order(places, new Random(Seed));
        var asked = share is { } part ? (int)Math.Ceiling(drawn.Count * part) : drawn.Count;

        var replacements = share is null
            ? Drawn(drawn, JudgedItems)
            : ReplacementsAt([.. drawn.Take(asked)], int.MaxValue);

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
        }
        else
        {
            // Every item of a place is judged, which is some thirty of them, and none where a word is held.
            await Assert.That(refused.Count).IsGreaterThanOrEqualTo(asked);
        }

        await Assert.That(projects).IsEqualTo(places.Count);
        await Assert.That(string.Join("\n", failures.Select(x => x.Text))).IsEqualTo(string.Empty);
    }

    // Places where something was offered and refused, each told by its unit and the text around it, with '|' where the cursor is. No draw
    // is needed to ask them, and every item is judged.
    [Test]
    // #350: only a reference on the way to a collection is the start of a source.
    [Arguments(
        "tests/Goodb.Benchmarks.PostgreSql/schema/bench.goql",
        "posts_with_latest_comments",
        "latest = (from c in p.|comments order by"
    )]
    [Arguments(
        "tests/Goodb.Benchmarks.PostgreSql/schema/bench.goql",
        "posts_with_latest_comments",
        "average(from c in p.|comments select"
    )]
    // #350: 'venue', of the key, gives the column of 'buffet' too.
    [Arguments(
        "tests/Goodb.Providers.ConformanceTests/schema/completed_keys.goql",
        "put_shift_of_venue",
        "else update { s.|note"
    )]
    public async Task What_is_offered_at_a_place_that_was_wrong_is_accepted(
        string path,
        string unit,
        string around
    )
    {
        var project = CheckedRepository.Projects.Single(x =>
            x.Files.Any(file => RepositoryProjects.NameOf(file.Path) == path)
        );

        var place = PlacesIn(project)
            .Single(x =>
                RepositoryProjects.NameOf(x.File.Path) == path
                && x.Offset == OffsetIn(x.File.Text, unit, around)
            );

        var replacements = ReplacementsAt([place], int.MaxValue);
        var refused = replacements.AsParallel().AsOrdered().SelectMany(RefusalsOf);

        await Assert.That(replacements).IsNotEmpty();
        await Assert.That(string.Join("\n", refused.Select(x => x.Text))).IsEqualTo(string.Empty);
    }

    // What lets an item be judged without the whole project. A pull request asks it of the project with the most files; a
    // share, of every one where there is a file to leave out, and of each of its files as it is too.
    [Test]
    public async Task A_file_is_told_with_what_it_reaches_what_the_whole_project_tells_it()
    {
        var isShare = ShareAsked() is not null;
        var count = isShare ? JudgedBothWaysOfAShare : JudgedBothWays;

        var several = PlacesOfRepository()
            .Where(x => x[0].Project.Files.Count > 1)
            .OrderByDescending(x => x[0].Project.Files.Count)
            .ToList();

        var compared = several
            .Take(isShare ? several.Count : 1)
            .Select(x => Drawn(RepositoryDraw.Order([x], new Random(Seed)), count))
            .ToList();

        var differences = Partitioner
            .Create(compared.SelectMany(x => x).ToList(), loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .Select(DifferenceOf)
            .OfType<string>()
            .ToList();

        var asTheyAre = isShare
            ? several.Select(x => x[0].Project).SelectMany(DifferencesAsItIs).ToList()
            : [];

        // To judge one that reaches the whole project compares nothing.
        var smaller = compared[0]
            .Count(x => x.Place.Project.Reach.Of(x.Place.File).Count < x.Place.Project.Files.Count);

        Console.WriteLine(
            $"items judged both ways: {string.Join(" + ", compared.Select(x => x.Count))}, {smaller} of the first with fewer files; different: {differences.Count}, and of files as they are: {asTheyAre.Count}"
        );

        // A small project may have fewer items than are asked for.
        await Assert.That(compared[0].Count).IsEqualTo(count);
        await Assert.That(compared.Select(x => x.Count)).All(x => x > 0);
        await Assert.That(smaller).IsGreaterThan(count / 2);
        await Assert.That(string.Join("\n", differences)).IsEqualTo(string.Empty);
        await Assert.That(string.Join("\n", asTheyAre)).IsEqualTo(string.Empty);
    }

    // A line of the list whose error was corrected would stay, and hide the next one. A pull request asks only the lines
    // of the files where the known ones are, and a share every place of those files.
    [Test]
    public async Task What_is_known_as_refused_is_refused_where_it_is_known_and_nowhere_else()
    {
        var isShare = ShareAsked() is not null;

        var items = KnownRefusals.Select(KnownItem.Of).ToHashSet();

        var expected = KnownRefusals
            .SelectMany(
                text => KnownPlaces.Where(x => x.Holds(KnownItem.Of(text))),
                (text, place) => (Text: text, place.Line, place.Times)
            )
            .ToHashSet();

        var places = PlacesOfRepository()
            .SelectMany(x => x)
            .Where(x => IsAskedForKnown(x, items, isShare))
            .ToList();

        var replacements = ReplacementsAt(places, int.MaxValue)
            .Where(x => items.Contains(KnownItem.Of(x)))
            // Several places may be of one word.
            .DistinctBy(x => (x.Place.File, x.Word, x.Item.Kind, x.Item.Label))
            .ToList();

        var refused = Partitioner
            .Create(replacements, loadBalance: true)
            .AsParallel()
            .SelectMany(x =>
                RefusalsOf(x)
                    .Where(y => KnownRefusals.Contains(y.Known))
                    .Select(y => (Text: y.Known, y.Line, x.Word.Start))
            )
            .Distinct()
            .GroupBy(x => (x.Text, x.Line))
            .Select(x => (x.Key.Text, x.Key.Line, Times: x.Count()))
            .ToHashSet();

        Console.WriteLine(
            $"known refusals: {KnownRefusals.Length}, at {expected.Count} places; places asked: {places.Count}; items judged: {replacements.Count}"
        );

        var wrong = (string[])
            [
                .. KnownRefusals.Except(expected.Select(x => x.Text)).Select(x => $"no place: {x}"),
                .. expected
                    .Except(refused)
                    .Select(x => $"known, and not refused {x.Times} times at '{x.Line}': {x.Text}"),
                .. refused
                    .Except(expected)
                    .Select(x => $"refused {x.Times} times at '{x.Line}', and not known: {x.Text}"),
            ];

        // An assertion shows the first of them alone, and each cut short.
        Console.WriteLine(string.Join("\n", wrong));

        await Assert.That(wrong).IsEmpty();
    }

    private static bool IsAskedForKnown(Place place, HashSet<KnownItem> items, bool isWholeFile)
    {
        var path = RepositoryProjects.NameOf(place.File.Path);

        return items.Any(x => x.Path == path)
            && (
                isWholeFile
                || KnownPlaces.Any(x =>
                    x.Path == path && x.Line == LineAt(place.File.Text, place.Offset)
                )
            );
    }

    private static int OffsetIn(string text, string unit, string around)
    {
        var before = around.IndexOf('|', StringComparison.Ordinal);
        var start = text.IndexOf(unit, StringComparison.Ordinal);

        return text.IndexOf(around.Remove(before, 1), start, StringComparison.Ordinal) + before;
    }

    // What is written on the line of a place, which a change above it does not move.
    private static string LineAt(string text, int offset)
    {
        var start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var end = text.IndexOf('\n', offset);

        return text[start..(end < 0 ? text.Length : end)].Trim();
    }

    private static double? ShareAsked() =>
        Environment.GetEnvironmentVariable("GOODB_ACCEPTED_SHARE") is { Length: > 0 } share
            ? double.Parse(share, CultureInfo.InvariantCulture)
            : null;

    // By project, and only those with a file that checks.
    private static List<List<Place>> PlacesOfRepository() =>
        [
            .. CheckedRepository
                .Projects.AsParallel()
                .AsOrdered()
                .Select(PlacesIn)
                .Where(x => x.Count > 0),
        ];

    private static List<Place> PlacesIn(RepositoryProject repositoryProject)
    {
        var (files, checkedOnce, names) = repositoryProject;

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

        var list = CompletionsIn(project, file, offset, comments);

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

    private static CompletionList CompletionsIn(
        JudgedProject project,
        ProjectFile file,
        int offset,
        DeclarationComments comments
    ) =>
        GoodbCompletions.At(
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

        var path = RepositoryProjects.NameOf(file.Path);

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
                    && !IsPathOfAnAggregate(x, item, file.Text[..word.Start])
                    && !IsEmptyCallOfAnIndex(x, item, word.Start)
                    && !IsEmptyCallOfTheLanguage(x, item, word.Start)
                    && !IsStepOfASource(x, replacement)
                )
                .Select(x => new Refusal(
                    $"{x.Descriptor.Id} [{item.Kind} {item.Label}] {path}",
                    offset,
                    LineAt(file.Text, word.Start),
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
            : $"[{replacement.Item.Label}] {RepositoryProjects.NameOf(file.Path)}@{offset}\nwith what it reaches:\n{alone}\nwith the whole project:\n{whole}";
    }

    // The files of a project that are told something else, without a change, with only what they reach.
    private static List<string> DifferencesAsItIs(JudgedProject project) =>
        [
            .. project
                .Files.AsParallel()
                .AsOrdered()
                .Where(x => Told(project.Reach.Of(x), x.Path) != Told(project.Checked, x.Path))
                .Select(x => RepositoryProjects.NameOf(x.Path)),
        ];

    private static string Told(IReadOnlyList<ProjectFile> files, string path) =>
        Told(ProjectCheck.Run(files, RepositoryProjects.Settings), path);

    private static string Told(CheckedProject project, string path) =>
        string.Join(
            "\n",
            project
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

    // A path to a collection begins with a reference, 'count(c.buyer.orders)', and only that much of it is written.
    private static bool IsPathOfAnAggregate(
        DiagnosticInfo diagnostic,
        Completion item,
        string before
    ) =>
        diagnostic.Descriptor.Id == "ORM143"
        && item.Kind == CompletionKind.Reference
        && diagnostic.Message.EndsWith("is one row, not a collection", StringComparison.Ordinal)
        && OpenAggregate().IsMatch(before);

    // As an empty aggregate: an index calls a function over a member (101), which is not written yet.
    private static bool IsEmptyCallOfAnIndex(
        DiagnosticInfo diagnostic,
        Completion item,
        int start
    ) =>
        diagnostic.Descriptor.Id == "ORM508"
        && item.Kind == CompletionKind.Function
        && diagnostic.Location?.TextSpan.Start == start
        && diagnostic.Message.StartsWith(
            $"'{item.Label}()' cannot be in an index of '",
            StringComparison.Ordinal
        )
        && diagnostic.Message.Contains("it names no member", StringComparison.Ordinal);

    // As an empty aggregate: a function of the language says what it takes (105).
    private static bool IsEmptyCallOfTheLanguage(
        DiagnosticInfo diagnostic,
        Completion item,
        int start
    ) =>
        diagnostic.Descriptor.Id == "ORM065"
        && item.Kind == CompletionKind.Function
        && diagnostic.Location?.TextSpan.Start == start
        && diagnostic.Message.StartsWith($"'{item.Label}' takes ", StringComparison.Ordinal)
        && diagnostic.Message.Contains(", as in '", StringComparison.Ordinal);

    // A reference is no source, and is right where the path goes on from it to one: the build takes some path of what is
    // offered after it.
    private static bool IsStepOfASource(DiagnosticInfo diagnostic, Replacement replacement) =>
        diagnostic.Descriptor.Id == "ORM143"
        && replacement.Item.Kind == CompletionKind.Reference
        && diagnostic.Message == $"'{replacement.Item.Label}' is one row, not a collection"
        && EndsInASource(
            replacement.Place.Project,
            Changed(replacement),
            replacement.Word.Start + replacement.Item.Text.Length,
            MostSteps
        );

    private static bool EndsInASource(JudgedProject project, ProjectFile file, int end, int steps)
    {
        var dotted = file with { Text = file.Text.Insert(end, ".") };
        var next = CompletionsIn(project, dotted, end + 1, new DeclarationComments()).Items;

        return next.Any(item =>
        {
            var longer = dotted with { Text = dotted.Text.Insert(end + 1, item.Text) };
            var last = end + 1 + item.Text.Length;

            var isRefused = ProjectCheck
                .Run(project.Reach.Of(longer), RepositoryProjects.Settings)
                .Diagnostics.Any(x =>
                    x.Descriptor.Id == "ORM143"
                    && x.Location?.FilePath == file.Path
                    && x.Location.TextSpan.Start == end + 1
                );

            return !isRefused || (steps > 1 && EndsInASource(project, longer, last, steps - 1));
        });
    }

    // Where a clause is put, what is wrong is that it comes out of order.
    private static bool IsAboutTheName(string code, string message, bool isClause) =>
        isClause
            ? message.Contains('→', StringComparison.Ordinal)
            : !NotAboutTheName.Contains(code)
                && !AboutHowItIsUsed.Any(x => message.Contains(x, StringComparison.Ordinal));

    [GeneratedRegex(@"\b(count|any|all|sum|average|min|max)\(\s*[\w.?]*$")]
    private static partial Regex OpenAggregate();

    [GeneratedRegex(@"(?<=^|\s)@\w")]
    private static partial Regex Annotation();

    [GeneratedRegex(@"(?m)^(?=[ \t]+(where|order by|skip|take|let|select)\b)")]
    private static partial Regex Clause();

    [GeneratedRegex(@"(?<=\})")]
    private static partial Regex Closed();

    // The 'zone' of 'in zone tz' holds the name after it, which is a second item once another word is in its place.
    [GeneratedRegex(@"\G(\w+\s*[.?(\[:<{]|(?<=\bin\s+)zone\s+[\w""])")]
    private static partial Regex HeldWord();

    [GeneratedRegex(@"^\w+ \[(?<kind>\w+) (?<label>[^\]]+)\] (?<path>\S+) ")]
    private static partial Regex KnownRefusalText();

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
    private sealed record Refusal(string Item, int Offset, string Line, string Message)
    {
        public string Known => $"{Item} {Message}";

        public bool IsKnown =>
            KnownRefusals.Contains(Known)
            && KnownPlaces.Any(x => x.Line == Line && x.Holds(KnownItem.Of(Known)));

        public string Text => $"{Item}@{Offset} {Message}";
    }

    /// <summary>What a line of <see cref="KnownRefusals"/> says of the item.</summary>
    /// <param name="Kind">The kind of the item.</param>
    /// <param name="Label">Its label.</param>
    /// <param name="Path">The file where it is offered, from the root of the repository.</param>
    private sealed record KnownItem(string Kind, string Label, string Path)
    {
        public static KnownItem Of(string known)
        {
            var parts = KnownRefusalText().Match(known);

            return parts.Success
                ? new KnownItem(
                    parts.Groups["kind"].Value,
                    parts.Groups["label"].Value,
                    parts.Groups["path"].Value
                )
                : throw new FormatException($"Not 'code [kind label] path message': {known}");
        }

        public static KnownItem Of(Replacement replacement) =>
            new(
                replacement.Item.Kind.ToString(),
                replacement.Item.Label,
                RepositoryProjects.NameOf(replacement.Place.File.Path)
            );
    }

    /// <summary>A line of a file where items of <see cref="KnownRefusals"/> are refused.</summary>
    /// <param name="Path">The file, from the root of the repository.</param>
    /// <param name="Line">What is written on the line, without what it is indented by.</param>
    /// <param name="Labels">The items that are refused there.</param>
    private sealed record KnownPlace(string Path, string Line, params string[] Labels)
    {
        /// <summary>At how many lines each is refused, where several of the file are written the same.</summary>
        public int Times { get; init; } = 1;

        public bool Holds(KnownItem item) => Path == item.Path && Labels.Contains(item.Label);
    }

    /// <summary>Where the completion is asked.</summary>
    private sealed record Place(JudgedProject Project, ProjectFile File, int Offset);

    /// <summary>An item to be put in place of a word of a file.</summary>
    /// <param name="Place">Where the completion was asked.</param>
    /// <param name="Word">The word that stands there.</param>
    /// <param name="Item">What is put in its place.</param>
    private sealed record Replacement(Place Place, TextSpan Word, Completion Item);
}
