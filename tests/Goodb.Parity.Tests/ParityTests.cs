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

    private const int LastMigrationNumber = 255;

    // 065: that a role does not exist is said by what creates the database, as the lack of an extension is.
    private const int UnknownRoleNumber = 523;

    // Told by 'create' alone, among the numbers of the collections with a table.
    private const int CollectionMoveNumber = 418;

    // Checked against a database by the tool (049, 063, 084), not during schema or unit compilation.
    private static readonly string[] NeverReported =
    [
        "ORM436",
        "ORM554",
        "ORM574",
        "ORM575",
        "ORM598",
        "ORM645",
        "ORM665",
    ];

    // 060, 077 and 095: of a property of the project, which no file is the place of.
    private static readonly string[] RulesOfTheSettings = ["ORM495", "ORM564", "ORM680", "ORM681"];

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

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        {
            // Only a project of SQLite alone is told that it cannot lock rows (059), use skip locked or hold a policy.
            Database = rule is "ORM494" or "ORM654" or "ORM696"
                ? TargetDatabase.Sqlite
                : TargetDatabase.Every,

            Accessibility =
                rule == "ORM495" ? TypeAccessibility.Unrecognized : TypeAccessibility.Public,

            DatabasesProblem = rule switch
            {
                "ORM564" => DatabasesProblem.Unrecognized,
                "ORM680" => DatabasesProblem.Missing,
                "ORM681" => DatabasesProblem.Renamed,
                _ => DatabasesProblem.None,
            },
        };

        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(library.Any(x => x.StartsWith(rule, StringComparison.Ordinal))).IsTrue();
        await Assert
            .That(library.Where(x => IsNowhere(x) && !RulesOfTheSettings.Contains(Id(x))))
            .IsEmpty();

        await AssertSame(files, settings);
    }

    [Test]
    public async Task Both_say_the_same_of_ORM585_on_SQLite_alone()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/app.goql",
                """
                module app

                entity Order {
                  id: Uuid @primary
                  note: String
                }

                entity Line {
                  id: Uuid @primary
                  order: Order
                }

                mutation place_order(order_id: Uuid, note: String, line_id: Uuid) {
                  with o = (insert Order x { x.id = order_id; x.note = note })
                  insert Line l { l.id = line_id; l.order = o }
                }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        {
            Database = TargetDatabase.Sqlite,
        };

        await Assert
            .That(Reports.OfTheLibrary(files, settings).Select(Id))
            .IsEquivalentTo(["ORM585"]);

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

        var settings = new ProjectSettings(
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
                module app

                entity User {
                  id: Int @primary
                }

                query broken() { from u in User select }

                query unknown() { from u in User where u.missing == 1 select u }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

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
                module app

                alias Loop = Loop

                entity Whole {
                  id: Int @primary
                }

                entity Lacking {
                  id: Int @primary
                  value: Loop
                }

                query lacking() { from l in Lacking where l.value == 1 select l }

                query unknown() { from w in Whole where w.missing == 1 select w }

                mutation remove_lacking() { delete Lacking l where l.value == 1 }

                mutation remove_unknown() { delete Whole w where w.gone == 1 }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(generator.Count).IsEqualTo(1);

        await Assert
            .That(library.Except(generator).Select(Id))
            .IsEquivalentTo(["ORM011", "ORM011"]);

        await Assert.That(generator.Except(library)).IsEmpty();
    }

    // 042: the generator holds no unit of a file with a syntax error, so a name is not taken by one.
    [Test]
    public async Task Both_say_the_same_of_a_function_named_as_a_unit_of_a_broken_file()
    {
        var files = new List<(string, string)>
        {
            ("schema/a.goql", "module app\n\nfunction fold(): Int = \"fold\"\n"),
            ("schema/b.goql", "module app\n\nquery fold() { select fold() }\n\nquery broken( }\n"),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);

        await Assert.That(library.Select(Id)).DoesNotContain("ORM371");
        await Assert.That(generator.Select(Id)).DoesNotContain("ORM371");
    }

    [Test]
    public async Task No_source_of_the_generator_names_a_descriptor()
    {
        var sources = Directory
            .GetFiles(
                Path.Combine(RepositorySchemas.Root, "src/Goodb.SourceGeneration"),
                "*.cs",
                SearchOption.AllDirectories
            )
            .Where(x => !x.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToList();

        await Assert.That(sources).IsNotEmpty();

        await Assert
            .That(sources.Where(x => File.ReadAllText(x).Contains("DiagnosticDescriptors")))
            .IsEmpty();
    }

    [Test]
    public async Task Both_say_the_same_of_a_project_with_a_link()
    {
        const string Unit = "query users() { from u in User select u }";

        var files = new List<(string, string)>
        {
            (
                "/project/Schema/app.goql",
                "module app\n\nentity User {\n  id: Int @primary\n}\n\n" + Unit
            ),
            ("/shared/more.goql", "module app\n\n" + Unit),
        };

        var settings = new ProjectSettings(
            "App",
            "/project/",
            NamingConvention.SnakeCase,
            new EquatableArray<FileLink>([new("/shared/more.goql", "Schema/more.goql")])
        );

        // Only the Link puts the two units in one namespace.
        await Assert
            .That(Reports.OfTheLibrary(files, settings).Select(Id))
            .IsEquivalentTo(["ORM057"]);

        await AssertSame(files, settings);
    }

    [Test]
    [Arguments("snake_case", 1)]
    [Arguments("verbatim", 0)]
    public async Task Both_say_the_same_of_a_project_with_a_naming_convention(
        string naming,
        int sharedTables
    )
    {
        var files = new List<(string, string)>
        {
            (
                "schema/app.goql",
                """
                module app

                entity AppUser {
                  id: Int @primary
                }

                entity App_user {
                  id: Int @primary
                }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConventions.Parse(naming), default);

        await Assert
            .That(Reports.OfTheLibrary(files, settings).Count(x => Id(x) == "ORM013"))
            .IsEqualTo(sharedTables);

        await AssertSame(files, settings);
    }

    [Test]
    public async Task A_rule_of_a_schema_is_not_excused_by_a_broken_file()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/app.goql",
                """
                module app

                entity User {
                  id: Int @primary
                  boss: Nobody
                }

                query broken() { from u in User select }

                query unknown() { from u in User where u.missing == 1 select u }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        await Assert
            .That(Reports.OfTheUnitsOfBrokenFiles(files, settings).Select(Id))
            .IsEquivalentTo(["ORM011"]);

        await AssertSame(files, settings);
    }

    // The generator takes no name from a broken file, so the library puts the units of whole files first.
    [Test]
    public async Task Both_report_a_name_at_the_same_unit_beside_a_broken_file()
    {
        var files = new List<(string, string)>
        {
            (
                "schema/a.goql",
                """
                module app

                entity User {
                  id: Int @primary
                }

                group dispose_async { query first() { from u in User select u } }

                query broken() { from u in User select }
                """
            ),
            (
                "schema/b.goql",
                """
                module app

                group dispose_async { query second() { from u in User select u } }
                """
            ),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        await Assert.That(Reports.OfTheGenerator(files, settings).Select(Id)).Contains("ORM055");
        await AssertSame(files, settings);
    }

    // 049, 055: records referring to types in other files and modules say the same in the build and ProjectCheck.Run.
    [Test]
    [Arguments(
        "module app; entity Venue { t: Int; id: Int; rules { primary(t, id) } }",
        "module other; entity Room { t: Int; id: Int; rules { primary(t, id) } }",
        "module app; record R { venue: Venue; room: other.Room }",
        ""
    )]
    [Arguments(
        "module app; entity Person { id: Int @primary }",
        "module other; entity Ignored { id: Int @primary }",
        "module app; record R { p: Person }",
        ""
    )]
    [Arguments(
        "module app; entity Keyless { name: String }",
        "module other; entity Ignored { id: Int @primary }",
        "module app; record R { k: Keyless }",
        "ORM633"
    )]
    [Arguments(
        "module app; record Inner { x: Int }",
        "module other; entity Ignored { id: Int @primary }",
        "module app; record R { i: Inner }",
        "ORM413"
    )]
    [Arguments(
        "module one; entity Venue { t: Int; id: Int; rules { primary(t, id) } }",
        "module two; entity Venue { t: Int; id: Int; rules { primary(t, id) } }",
        "module app; record R { v: Venue }",
        "ORM043"
    )]
    [Arguments(
        "module one; trait Named { name: String }",
        "module two; abstract entity Base { id: Int @primary }",
        "module app; record R { a: one.Named; b: two.Base; c: Missing }",
        "ORM324"
    )]
    public async Task Both_say_the_same_of_a_record_referring_to_types_in_other_files(
        string first,
        string second,
        string records,
        string expectedId
    )
    {
        var files = new List<(string, string)>
        {
            ("schema/first.goql", first),
            ("schema/second.goql", second),
            ("schema/records.goql", records),
        };

        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        if (expectedId.Length == 0)
        {
            await Assert.That(Reports.OfTheLibrary(files, settings)).IsEmpty();
        }
        else
        {
            await Assert
                .That(Reports.OfTheLibrary(files, settings).Select(Id))
                .Contains(expectedId);
        }

        await AssertSame(files, settings);
    }

    private static async Task AssertSame(
        IReadOnlyList<(string Path, string Text)> files,
        ProjectSettings settings
    )
    {
        var generator = Reports.OfTheGenerator(files, settings);
        var library = Reports.OfTheLibrary(files, settings);
        await Assert.That(generator.Except(library)).IsEmpty();

        // What only the library says is of the units of a file that the generator writes no code for.
        await Assert
            .That(
                library.Except(generator).Except(Reports.OfTheUnitsOfBrokenFiles(files, settings))
            )
            .IsEmpty();

        if (Reports.BrokenFiles(files, settings).Count == 0)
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
            is (>= FirstMigrationNumber and <= LastMigrationNumber)
                or UnknownRoleNumber
                or CollectionMoveNumber;
}
