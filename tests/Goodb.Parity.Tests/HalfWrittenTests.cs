using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Parity.Tests;

// Feature 036: an editor asks about a file at every key, so that what is half written has its diagnostics like the rest:
// one unit that no rule expected would take away those of the whole project.
public sealed partial class HalfWrittenTests
{
    // The words of the examples are many: this takes one in three, each of them in every way below.
    private const int Step = 3;

    private const string Schema = """
        module app;

        entity User {
          id: Int @primary;
          fax: Strin?;
          boss: User?;
        }

        entity Post {
          id: Int @primary;
          writer: Use;
          notes: List<Note>(index: position);
        }

        entity Note {
          id: Int @primary;
          post: Post;
          other: Pos;
          position: Int;
        }


        """;

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("query q() { from u in User select u }")]
    [Arguments("query q() { from u in User order by u.fax select u { id } }")]
    [Arguments("query q() { from p in Post select p { id, writer } }")]
    [Arguments("query q() { from p in Post select p { writer: { id } } }")]
    [Arguments("query q() { from p in Post select p { notes: { id, other } } }")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id u.fax = id } }")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id } returning u }")]
    [Arguments("mutation m(id: Int) { insert Note n { n.id = id n.post = id n.other = id } }")]
    [Arguments("mutation m(id: Int) { update Post p where p.id == id set { p.writer = id } }")]
    [Arguments(
        "mutation m(id: Int) { with u = (insert User x { x.id = id }) insert Post p { p.id = id p.writer = u } }"
    )]
    public async Task A_type_that_does_not_exist_is_told_beside_the_units_that_reach_it(string unit)
    {
        var files = new List<(string, string)> { ("schema/app.goql", Schema + unit) };

        var generator = Reports.OfTheGenerator(files, Settings);
        var library = Reports.OfTheLibrary(files, Settings);

        await Assert.That(generator.Count(x => x.Contains("'Strin'"))).IsEqualTo(1);
        await Assert.That(library).IsEquivalentTo(generator);
    }

    // What moves an entity to another file has it in both for a while.
    [Test]
    public async Task An_entity_in_two_files_is_told_though_another_one_refers_to_it()
    {
        const string User = "entity User { id: Int @primary; name: String; } ";

        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app; " + User),
            (
                "schema/b.goql",
                "module app; "
                    + User
                    + "entity Post { id: Int @primary; writer: User; } "
                    + "query q() { from p in Post select p { id, writer: { name } } }"
            ),
        };

        var generator = Reports.OfTheGenerator(files, Settings);
        var library = Reports.OfTheLibrary(files, Settings);

        await Assert.That(generator).Count().IsEqualTo(1);
        await Assert.That(generator[0]).StartsWith("ORM013");
        await Assert.That(library).IsEquivalentTo(generator);
    }

    // The first declaration is the one that counts, also for the type of what refers to it.
    [Test]
    [Arguments(
        "query q(id: Int) { from p in Post where p.writer.id == id select p { id, writer: { id } } }"
    )]
    [Arguments("query q(ids: List<Int>) { from p in Post where p.writer.id in ids select p }")]
    [Arguments("mutation m(id: Int) { insert Post p { p.id = 1 p.writer = id } }")]
    [Arguments("mutation m(id: Int) { update Post p where p.id == 1 set { p.writer = id } }")]
    public async Task An_entity_declared_again_with_another_key_is_told_once(string unit)
    {
        var files = new List<(string, string)>
        {
            (
                "schema/a.goql",
                "module app; entity User { id: Int @primary; } entity User { id: String @primary; } "
                    + $"entity Post {{ id: Int @primary; writer: User; }} {unit}"
            ),
        };

        var generator = Reports.OfTheGenerator(files, Settings);
        var library = Reports.OfTheLibrary(files, Settings);

        await Assert.That(generator).Count().IsEqualTo(1);
        await Assert.That(generator[0]).StartsWith("ORM013");
        await Assert.That(library).IsEquivalentTo(generator);
    }

    [Test]
    [Arguments("query q(x: I) { from u in User select { a = x } }")]
    [Arguments("query q(x: List<I>) { from u in User where u.id in x select { a = x } }")]
    [Arguments("mutation m(id: I) { insert User u { u.id = id } }")]
    [Arguments("mutation m(id: I) { update User u where u.id == id set { u.boss = id } }")]
    public async Task A_parameter_whose_type_is_half_written_is_told(string unit)
    {
        var files = new List<(string, string)> { ("schema/app.goql", Schema + unit) };

        var library = Reports.OfTheLibrary(files, Settings);

        await Assert
            .That(library.Count(x => x.Contains("unknown parameter type 'I'")))
            .IsEqualTo(1);
    }

    [Test]
    public async Task The_library_answers_wherever_the_examples_are_cut_or_changed()
    {
        var folder = Path.Combine(RepositorySchemas.Root, "tooling/grammar/examples");

        var files = Directory
            .GetFiles(folder, "*.goql")
            .Order(StringComparer.Ordinal)
            .Select(x => new ProjectFile(x, File.ReadAllText(x)))
            .ToList();

        var changed = files.SelectMany(x =>
            HalfWritten(x.Text).Select(text => x with { Text = text })
        );

        var answered = 0;
        var failures = new ConcurrentBag<string>();

        Parallel.ForEach(
            changed,
            file =>
            {
                try
                {
                    ProjectCheck.Run(
                        [.. files.Select(x => x.Path == file.Path ? file : x)],
                        Settings
                    );

                    Interlocked.Increment(ref answered);
                }
                catch (Exception failure)
                {
                    failures.Add($"{failure}\n{file.Text}");
                }
            }
        );

        await Assert.That(failures.FirstOrDefault()).IsNull();
        await Assert.That(answered).IsGreaterThan(1000);
    }

    // The text up to a word, and the whole of it without the word, with another one, and with the word not finished.
    private static IEnumerable<string> HalfWritten(string text) =>
        Word()
            .Matches(text)
            .Where((_, i) => i % Step == 0)
            .SelectMany(word =>
            {
                var before = text[..word.Index];
                var after = text[(word.Index + word.Length)..];

                return new[]
                {
                    before,
                    before + after,
                    before + "x" + after,
                    before + word.Value[..^1] + after,
                };
            });

    [GeneratedRegex(@"\w+|[^\s\w]")]
    private static partial Regex Word();
}
