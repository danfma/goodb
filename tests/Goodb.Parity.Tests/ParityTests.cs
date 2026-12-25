using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Parity.Tests;

// Feature 036: the generator and the single entry of Goodb.Language say the same of the same project, to the id, the
// text and the position. The corpus holds one project for each rule of a schema and of a unit.
public sealed class ParityTests
{
    // Said by the migration checks, which are no part of the schema or of a unit.
    private const int FirstMigrationNumber = 230;

    private const int LastMigrationNumber = 251;

    // Declared, and reported by nothing.
    private static readonly string[] NeverReported = ["ORM023", "ORM027"];

    // Not '.goql', so that what reads every schema of the repository does not take these for schemas of it.
    private const string Suffix = ".corpus";

    public static IEnumerable<string> Rules() =>
        Directory
            .GetDirectories(CorpusFolder)
            .Select(x => Path.GetFileName(x))
            .Order(StringComparer.Ordinal);

    private static string CorpusFolder => Path.Combine(AppContext.BaseDirectory, "Corpus");

    [Test]
    [MethodDataSource(nameof(Rules))]
    public async Task Both_say_the_same_of_a_project_that_breaks_a_rule(string rule)
    {
        var files = FilesUnder(Path.Combine(CorpusFolder, rule));
        var settings = new GeneratorConfig("", "", NamingConvention.SnakeCase, default);

        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(library.Any(x => x.StartsWith(rule, StringComparison.Ordinal))).IsTrue();
        await Assert.That(library.Where(IsNowhere)).IsEmpty();
        await AssertSame(files, settings);
    }

    [Test]
    public async Task Every_rule_of_a_schema_or_a_unit_has_a_project()
    {
        var reported = typeof(DiagnosticDescriptors)
            .GetFields()
            .Select(x => x.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .Select(x => x.Id)
            .Where(x => !IsOfMigrations(x))
            .Except(NeverReported, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        await Assert.That(reported.Except(Rules(), StringComparer.Ordinal)).IsEmpty();
    }

    public static IEnumerable<string> RepositoryProjects() => RepositorySchemas.Projects;

    [Test]
    [MethodDataSource(nameof(RepositoryProjects))]
    public async Task Both_say_the_same_of_a_project_of_the_repository(string project)
    {
        var folder = Path.Combine(RepositorySchemas.Root, project);

        var files = RepositorySchemas
            .FilesOf(project)
            .Select(x => Path.Combine(RepositorySchemas.Root, x))
            .Select(x => (x, File.ReadAllText(x)))
            .ToList();

        var settings = new GeneratorConfig(
            Path.GetFileName(folder),
            folder,
            NamingConvention.SnakeCase,
            default
        );

        await AssertSame(files, settings);
    }

    [Test]
    public async Task The_library_alone_judges_the_units_of_a_file_that_has_a_syntax_error()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/app.goql",
                """
                module app;

                entity User {
                  @primary id: Int;
                }

                query broken() { from u in User select }

                query unknown() { from u in User where u.missing == 1 select u }
                """
            ),
        };

        var settings = new GeneratorConfig("", "", NamingConvention.SnakeCase, default);

        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(generator.Select(Id)).IsEquivalentTo(["ORM001"]);
        await Assert.That(library.Select(Id)).IsEquivalentTo(["ORM001", "ORM011"]);
    }

    [Test]
    public async Task The_library_alone_judges_the_units_beside_one_that_reaches_a_lacking_entity()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/app.goql",
                """
                module app;

                alias Loop = Loop;

                entity Whole {
                  @primary id: Int;
                }

                entity Lacking {
                  @primary id: Int;
                  value: Loop;
                }

                query lacking() { from l in Lacking where l.value == 1 select l }

                query unknown() { from w in Whole where w.missing == 1 select w }

                mutation remove_lacking() { delete Lacking l where l.value == 1 }

                mutation remove_unknown() { delete Whole w where w.gone == 1 }
                """
            ),
        };

        var settings = new GeneratorConfig("", "", NamingConvention.SnakeCase, default);

        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(generator.Count).IsEqualTo(1);

        await Assert
            .That(library.Except(generator).Select(Id))
            .IsEquivalentTo(["ORM011", "ORM011"]);

        await Assert.That(generator.Except(library)).IsEmpty();
    }

    private static async Task AssertSame(
        IReadOnlyList<(string Path, string Text)> files,
        GeneratorConfig settings
    )
    {
        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);
        var broken = Reports.BrokenFiles(files, settings);

        await Assert.That(generator.Except(library)).IsEmpty();

        // What only the library says is about a file that the generator writes no code for.

        await Assert
            .That(library.Except(generator).Where(x => !Reports.IsAbout(x, broken)))
            .IsEmpty();

        if (broken.Count == 0)
        {
            await Assert.That(library.Count).IsEqualTo(generator.Count);
        }
    }

    private static List<(string Path, string Text)> FilesUnder(string folder) =>
        [
            .. Directory
                .GetFiles(folder, "*.goql" + Suffix, SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(x =>
                    (
                        Path.GetRelativePath(folder, x).Replace('\\', '/')[..^Suffix.Length],
                        File.ReadAllText(x)
                    )
                ),
        ];

    // A diagnostic with no length points at nothing that is written.
    private static bool IsNowhere(string line) =>
        line.Split(" | ")[4].EndsWith("+0", StringComparison.Ordinal);

    private static string Id(string line) => line.Split(" | ")[0];

    private static bool IsOfMigrations(string id) =>
        int.Parse(id["ORM".Length..], System.Globalization.CultureInfo.InvariantCulture)
            is >= FirstMigrationNumber
                and <= LastMigrationNumber;
}
