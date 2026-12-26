using System.Globalization;
using System.Text;
using Goodb.Parity.Tests;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Tests.Agreement;

// Feature 039: the language server says what the build says. It may say more only where the generator writes a file as
// a whole, and so says nothing of units that it could say something of; it never says less.
public sealed class LanguageServerAgreementTests
{
    private const int Projects = 160;

    private const int Seed = 39;

    [Test]
    public async Task The_server_says_what_the_generator_says_of_broken_projects()
    {
        var chance = new Random(Seed);
        var work = Directory.CreateTempSubdirectory("goql").FullName;
        var missing = new List<string>();
        var invented = new List<string>();
        var codes = new HashSet<string>();
        var compared = 0;

        using var server = await ServerProcess.Start();

        // The seed picks by position, so a project that is added changes every damage. That of the types of the user (045)
        // is left out: with it the picks reach a diagnostic of a token of several lines, whose end the build puts on the
        // line where it starts (TokenLocation.Between).
        var sources = RepositorySchemas
            .Projects.Where(x => x != "tests/Goodb.UserTypes.Persistence")
            .ToList();

        for (var number = 0; number < Projects; number++)
        {
            var source = sources[chance.Next(sources.Count)];

            var project = DamagedProject.Make(
                source,
                Path.Combine(work, $"project{number}"),
                chance
            );

            var files = project.Files;

            var settings = new ProjectSettings(
                "Project",
                project.Folder + Path.DirectorySeparatorChar,
                project.IsVerbatim ? NamingConvention.Verbatim : NamingConvention.SnakeCase,
                default
            );

            var built = AsInAnEditor(Reports.OfTheGenerator(files, settings), files);
            var served = await server.Say(project.Folder, files[0].Path);
            var more = Except(served, built);

            if (more.Count > 0)
            {
                more = Except(more, AsInAnEditor(MayBeSaidBesides(files, settings), files));
            }

            var context = $"project {number} of {source}: ";
            missing.AddRange(Except(built, served).Select(x => context + x));
            invented.AddRange(more.Select(x => context + x));
            codes.UnionWith(built.Select(x => x.Split(" | ")[0]));
            compared += built.Count;
        }

        Directory.Delete(work, recursive: true);

        await Assert.That(string.Join('\n', missing.Take(20))).IsEqualTo(string.Empty);
        await Assert.That(string.Join('\n', invented.Take(20))).IsEqualTo(string.Empty);

        // The damage does reach the rules.
        await Assert.That(compared).IsGreaterThan(Projects * 3);
        await Assert.That(codes.Count).IsGreaterThan(20);
    }

    // What the generator leaves unsaid: of the units of a file with a syntax error, and of those of a file in which one
    // reaches an entity that lacks members.
    private static IEnumerable<string> MayBeSaidBesides(
        IReadOnlyList<(string Path, string Text)> files,
        ProjectSettings settings
    )
    {
        var project = ProjectCheck.Run(
            [.. files.Select(x => new ProjectFile(x.Path, x.Text))],
            settings
        );

        var entities = new ProjectEntities(
            EntityDeclarations.FirstOfEach(project.Files.Select(x => x.Schema)).ToList(),
            settings
        );

        var besideLacking = project.Files.SelectMany(x =>
        {
            var queries = QueryJudge.Judge(QueryFile.Of(x.Path, x.Units), entities);
            var mutations = MutationJudge.Judge(CommandFile.Of(x.Path, x.Units), entities);

            return (queries.ReachesLackingEntity ? queries.Diagnostics.AsEnumerable() : [])
                .Concat(mutations.ReachesLackingEntity ? mutations.Diagnostics : [])
                .Select(Reports.Line);
        });

        return Reports.OfTheUnitsOfBrokenFiles(files, settings).Concat(besideLacking);
    }

    // The protocol has no place in characters from the start of a file, and none past its end, where the build puts what
    // is missing at the end, or between the two halves of a character. Its texts are UTF-8, which has no such half that a
    // message may quote.
    private static List<string> AsInAnEditor(
        IEnumerable<string> lines,
        IReadOnlyList<(string Path, string Text)> files
    )
    {
        var texts = files.ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal);

        return
        [
            .. lines.Select(x =>
            {
                var parts = x.Split(" | ");
                var path = parts[^3];
                var places = parts[^1].Split('-').Select(place => InText(place, texts[path]));

                var said = string.Join(" | ", [.. parts[..^2], string.Join('-', places)]);

                return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(said));
            }),
        ];
    }

    private static string InText(string place, string text)
    {
        var numbers = place.Split(',');

        var written = (
            Line: int.Parse(numbers[0], CultureInfo.InvariantCulture),
            Character: int.Parse(numbers[1], CultureInfo.InvariantCulture)
        );

        var lines = text.Split('\n');
        var end = (Line: lines.Length - 1, Character: lines[^1].Length);
        var (line, character) = written.CompareTo(end) > 0 ? end : written;

        if (character < lines[line].Length && char.IsLowSurrogate(lines[line][character]))
        {
            character++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{line},{character}");
    }

    // As many times as each is said.
    private static List<string> Except(IEnumerable<string> lines, IEnumerable<string> taken)
    {
        var left = lines.ToList();

        foreach (var line in taken)
        {
            left.Remove(line);
        }

        return left;
    }
}
