using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Parity.Tests;

// Feature 036: what is not finished is told once, by its syntax error. Nothing that only follows from it is said.
public sealed partial class HalfWrittenTests
{
    private const string Accounts = """
        module app

        entity User {
          id: Int @primary
          name: String
          boss: User?
        }

        entity Item {
          id: Int @primary @generated
          name: String
        }


        """;

    [Test]
    public async Task A_unit_that_is_cut_at_a_word_gets_no_error_that_follows_from_the_cut()
    {
        var examples = Path.Combine(RepositorySchemas.Root, "tooling/grammar/examples");

        var files = Directory
            .GetFiles(examples, "*.goql")
            .Order(StringComparer.Ordinal)
            .Select(x => new ProjectFile(x, File.ReadAllText(x)))
            .ToList();

        var whole = Check(files, files[0].Path);
        var consequences = new ConcurrentBag<string>();
        var cuts = 0;

        var written = files
            .Where(x => UnitStart().IsMatch(x.Text))
            .SelectMany(x => EachWord().Matches(x.Text).Select(word => (File: x, At: word.Index)));

        Parallel.ForEach(
            written,
            cut =>
            {
                Interlocked.Increment(ref cuts);

                var unit = UnitStart()
                    .Matches(cut.File.Text)
                    .Select(x => x.Index)
                    .LastOrDefault(x => x < cut.At);

                var text = cut.File.Text[..cut.At];
                var given = files.Select(x => x == cut.File ? x with { Text = text } : x).ToList();
                var said = Check(given, cut.File.Path);

                var whollySaid = whole.All.Where(x => x.Path == cut.File.Path).ToList();

                var before = whollySaid.Where(x => x.Start < unit).Select(x => x.Line);
                var saidBefore = said.InFile.Where(x => x.Start < unit).Select(x => x.Line);

                var added = said
                    .InFile.Where(x => x.Start >= unit && !x.IsOfTheParser)
                    .Select(x => x.Line)
                    .Except(whollySaid.Select(x => x.Line));

                foreach (
                    var line in added
                        .Concat(saidBefore.Except(before))
                        .Concat(before.Except(saidBefore))
                )
                {
                    consequences.Add(
                        $"{line.Split(" | ")[0]} | {line.Split(" | ")[2]} | after: {Tail(text)}"
                    );
                }
            }
        );

        await Assert.That(string.Join("\n", consequences.Order(StringComparer.Ordinal))).IsEmpty();
        await Assert.That(cuts).IsGreaterThan(500);
    }

    [Test]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id; u.name = } }")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = } }")]
    [Arguments("mutation m(id: Int) { insert User u {")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id; x.name = id } }")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id u.name } }")]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.name = } }")]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set {")]
    [Arguments(
        "mutation m(id: Int) { insert User u matched by u.id { u.id = id; u.name = \"a\" } else update { u.name = } }"
    )]
    [Arguments(
        "mutation m(id: Int) { insert Item i matched by i.id { overwrite i.id = i.name = \"a\" } else discard }"
    )]
    [Arguments(
        "mutation m(id: Int) { with u = (insert User x { x.id = id; x.name = }); insert User y { y.id = id; y.name = \"b\"; y.boss = u } }"
    )]
    [Arguments("mutation m(id: Int, name:) { insert User u { u.id = id; u.name = name } }")]
    [Arguments("mutation m(id: Int, name:) { delete User u where u.name == name }")]
    [Arguments("query q(id: Int, name:) { from u in User where u.name == name select u }")]
    [Arguments("query q(id: Int, name:) { from u in User where u.id == id when name select u }")]
    [Arguments("query q(n:) { from u in User order by u.id take n select u }")]
    [Arguments("query q(id: Int, name:) { from u in User select u { id; label = name } }")]
    [Arguments("query q() { from u in User where u.name")]
    [Arguments("query q() { from u in User where u.id == 1 && u.name")]
    [Arguments("query q() { from u in User join i in Item on i.name")]
    [Arguments("query q(id: Int? = null) { from u in User where u.id == id")]
    [Arguments("query q(n: Int? = null) { from u in User order by u.id take n")]
    [Arguments("query q(id: Int?) { from u in User where u.id == id")]
    [Arguments("query q(n: Int = 5) { from u in User order by u.id take n")]
    [Arguments("query q(id: Int? = ) { from u in User where u.id == id when id select u }")]
    [Arguments("query q(id: Int = ) { from u in User where u.id == id select u }")]
    [Arguments("query q(id: Int =")]
    [Arguments("query q(id: optional ) { from u in User where u.id == id when id select u }")]
    [Arguments("query q(id: optional Int) { from u in User where u.id == id when id select u }")]
    [Arguments("query q(limit: Int) { from u in User where limit")]
    [Arguments("mutation m(id: Int) { delete User u where u.name")]
    [Arguments("query q(x: In")]
    [Arguments("query q(x: In) { from u in User where x select u }")]
    [Arguments("query q(x: In) { from u in User where !x select u }")]
    [Arguments("query q(x: In) { from u in User where u.id == x select u }")]
    [Arguments("query q(x: In) { from u in User where u.id + x > 0 select u }")]
    [Arguments("query q(x: In) { from u in User where starts_with(x, \"a\") select u }")]
    [Arguments("query q(x: In) { from u in User where starts_with(u.name, x) select u }")]
    [Arguments("query q(x: List<In>) { from u in User where u.id in x select u }")]
    [Arguments("query q(x: In) { from u in User order by u.id take x select u }")]
    [Arguments("mutation m(x: In) { insert User u { u.id = x; u.name = x } }")]
    [Arguments("mutation m(x: In) { update User u where u.id == x set { u.boss = x } }")]
    public async Task What_is_not_finished_is_told_only_by_its_syntax_error(string unit)
    {
        var said = Check([new ProjectFile("schema/app.goql", Accounts + unit)], "schema/app.goql");

        await Assert.That(said.All).IsNotEmpty();
        await Assert.That(said.All.Where(x => !x.IsOfTheParser).Select(x => x.Line)).IsEmpty();
    }

    [Test]
    [Arguments("mutation m(id: Int) { insert User u { u.nmae = id; u.name = } }", "ORM011")]
    [Arguments(
        "mutation m(id: Int) { insert User u { u.id = id; u.id = id; u.name = } }",
        "ORM028"
    )]
    [Arguments("mutation m(id: Int, name:) { delete User u where u.nmae == id }", "ORM011")]
    [Arguments("query q() { from u in User where u.name && u.id", "ORM065")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id } }", "ORM026")]
    [Arguments("query q() { from u in User where u.name select u }", "ORM065")]
    [Arguments("query q(id: Int? = null) { from u in User where u.id == id select u }", "ORM061")]
    public async Task What_is_wrong_with_the_part_that_is_there_is_still_told(
        string unit,
        string id
    )
    {
        var said = Check([new ProjectFile("schema/app.goql", Accounts + unit)], "schema/app.goql");

        await Assert
            .That(said.All.Count(x => x.Line.StartsWith(id, StringComparison.Ordinal)))
            .IsEqualTo(1);
    }

    private static (IReadOnlyList<Said> All, IReadOnlyList<Said> InFile) Check(
        IReadOnlyList<ProjectFile> files,
        string path
    )
    {
        var checkedProject = ProjectCheck.Run(files, Settings);

        var parsed = checkedProject
            .Files.SelectMany(x => x.Units.Diagnostics)
            .ToHashSet(ReferenceEqualityComparer.Instance);

        var all = checkedProject
            .Diagnostics.Select(x => new Said(
                x.Location?.FilePath ?? string.Empty,
                x.Location?.TextSpan.Start ?? 0,
                $"{x.Descriptor.Id} | {x.Location?.TextSpan.Start} | {x.Message}",
                parsed.Contains(x)
            ))
            .ToList();

        return (all, all.Where(x => x.Path == path).ToList());
    }

    private static string Tail(string text) =>
        string.Join(' ', text[Math.Max(0, text.Length - 50)..].Split((char[]?)null));

    [GeneratedRegex(@"^[ \t]*(query|mutation|group)\b", RegexOptions.Multiline)]
    private static partial Regex UnitStart();

    [GeneratedRegex(@"\w+|[^\s\w]")]
    private static partial Regex EachWord();

    private sealed record Said(string Path, int Start, string Line, bool IsOfTheParser);
}
