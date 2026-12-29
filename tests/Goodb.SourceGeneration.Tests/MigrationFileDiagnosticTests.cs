using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The build reads the migrations and the lock (specs/031, piece E).</summary>
public sealed class MigrationFileDiagnosticTests
{
    private const string Schema = "module app;\nentity User { id: Uuid @primary; }\n";
    private const string Folder = "/work/App/migrations/";

    private static readonly string[] MissingLock = ["ORM234"];

    [Test]
    public async Task Reports_what_the_files_show_with_their_places()
    {
        var diagnostics = Run(
            [],
            File("0001_create.goml", "module app;"),
            File("0003_tidy.goml", "module app;"),
            File(
                "migrations.lock",
                "goodb-migrations 1 naming=snake_case\n<<<<<<< HEAD\n=======\n>>>>>>> main\n"
            )
        );

        await Assert
            .That(string.Join("\n", diagnostics.Select(Said)))
            .IsEqualTo(
                """
                Error ORM232 /work/App/migrations/0003_tidy.goml(1,1)
                Error ORM234 /work/App/migrations/migrations.lock(2,1)
                """
            );
    }

    [Test]
    public async Task Reports_a_file_with_the_former_extension()
    {
        var diagnostics = Run([], File("0001_create.goqm", "module app;"), Listed("create"));

        await Assert
            .That(string.Join("\n", diagnostics.Select(Said)))
            .IsEqualTo("Error ORM234 /work/App/migrations/0001_create.goqm(1,1)");
    }

    [Test]
    [Arguments("create module goodb;")]
    [Arguments("create module goodb;\nrename module goodb to app;")]
    [Arguments("create module app @schema(\"goodb\");")]
    [Arguments(
        "create module app;\ncreate @table(\"item\", schema: \"goodb\") entity Item { id: Int @primary; }"
    )]
    public async Task Refuses_tables_in_the_schema_of_the_history(string migration)
    {
        var diagnostics = Run([], File("0001_create.goml", migration), Listed("create"));

        await Assert
            .That(string.Join("\n", diagnostics.Select(x => x.ToString())))
            .Contains("ORM236");

        await Assert
            .That(
                diagnostics.Single(x => x.Id == "ORM236").GetMessage(CultureInfo.InvariantCulture)
            )
            .Contains("holds the history of migrations");
    }

    // One that no lock records yet may still be written otherwise; a recorded one is history (079).
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_length_of_one_number_is_refused_in_a_new_migration_alone(bool isRecorded)
    {
        const string migration =
            "create module app;\ncreate entity User { id: Uuid @primary; code: String @length(8); }";

        var files = isRecorded
            ? new[] { File("0001_create.goml", migration), Listed("create") }
            :
            [
                File("0001_create.goml", migration),
                File("migrations.lock", "goodb-migrations 1 naming=snake_case\n"),
            ];

        var said = Run([], files)
            .Where(x => x.Id == "ORM118")
            .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            .ToList();

        await Assert.That(said.Count).IsEqualTo(isRecorded ? 0 : 1);
        await Assert.That(string.Concat(said).Contains("String(8)")).IsEqualTo(!isRecorded);
    }

    [Test]
    public async Task Warns_of_a_stale_hash()
    {
        var diagnostics = Run(
            [],
            File("0001_create.goml", "module app;"),
            File(
                "migrations.lock",
                "goodb-migrations 1 naming=snake_case\ncreate sha256:"
                    + new string('0', 64)
                    + " 1\n"
            )
        );

        await Assert
            .That(Said(diagnostics.Single()))
            .IsEqualTo("Warning ORM235 /work/App/migrations/migrations.lock(2,1)");
    }

    [Test]
    public async Task Holds_the_lock_to_the_convention_of_the_project()
    {
        var diagnostics = Run(
            new() { ["build_property.GoodbNamingConvention"] = "verbatim" },
            File("0001_create.goml", ""),
            File(
                "migrations.lock",
                "goodb-migrations 1 naming=snake_case\ncreate sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855 1\n"
            )
        );

        await Assert.That(diagnostics.Single().Id).IsEqualTo("ORM234");
    }

    [Test]
    public async Task A_file_listed_twice_is_one()
    {
        var diagnostics = Run([], File("0001_create.goml", ""), File("0001_create.goml", ""));

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(MissingLock);
    }

    [Test]
    [Arguments("false")]
    [Arguments("False")]
    [Arguments(" FALSE ")]
    public async Task The_property_turns_the_checks_off(string value)
    {
        var diagnostics = Run(
            new() { ["build_property.GoodbMigrationChecks"] = value },
            File("create.goml", ""),
            File("migrations.lock", "nonsense")
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("true")]
    public async Task The_checks_are_on_otherwise(string value)
    {
        var diagnostics = Run(
            new() { ["build_property.GoodbMigrationChecks"] = value },
            File("create.goml", "")
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    // Only a file of exactly that name is the lock: a project has other files ending in .lock.
    [Test]
    public async Task Other_files_are_none_of_its_business()
    {
        var diagnostics = Run(
            [],
            File("packages.lock", "nonsense"),
            File("old-migrations.lock", "nonsense"),
            File("0001_create.json", "{}")
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task An_edit_of_a_migration_emits_nothing_again()
    {
        var migration = File("0001_create.goml", "module app;");
        var driver = Driver(new TestAdditionalText("schema/app.goql", Schema), migration);
        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(migration, File("0001_create.goml", "module other;"))
            .RunGenerators(compilation);

        var outputs = driver
            .GetRunResult()
            .Results[0]
            .TrackedOutputSteps.SelectMany(x => x.Value)
            .SelectMany(x => x.Outputs)
            .Select(x => x.Reason);

        var steps = driver.GetRunResult().Results[0].TrackedSteps;

        await Assert
            .That(Reasons(steps["CheckMigrations"]))
            .Contains(IncrementalStepRunReason.Modified);

        await Assert.That(Reasons(steps["ParseSchema"]).All(IsKept)).IsTrue();
        // One output is made again: the one that reports on the migrations.
        await Assert.That(outputs.Count(x => !IsKept(x))).IsEqualTo(1);
    }

    [Test]
    public async Task An_edit_of_a_schema_does_not_read_the_lock_again()
    {
        var schema = new TestAdditionalText("schema/app.goql", Schema);

        var driver = Driver(
            schema,
            File("0001_create.goml", ""),
            File("migrations.lock", "goodb-migrations 1 naming=snake_case\n")
        );

        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(
                schema,
                new TestAdditionalText(
                    "schema/app.goql",
                    Schema + "entity Note { id: Int @primary; }"
                )
            )
            .RunGenerators(compilation);

        var steps = driver.GetRunResult().Results[0].TrackedSteps;

        await Assert.That(Reasons(steps["LoadMigrationFiles"]).All(IsKept)).IsTrue();
        await Assert.That(Reasons(steps["CheckMigrations"]).All(IsKept)).IsTrue();
    }

    [Test]
    public async Task An_edit_of_a_unit_emits_no_entity_again()
    {
        const string Unit = "module app;\nquery all_users() { from u in User select u }\n";
        var units = new TestAdditionalText("schema/units.goql", Unit);
        var driver = Driver(new TestAdditionalText("schema/app.goql", Schema), units);
        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);
        var before = Entities(driver);

        driver = driver
            .ReplaceAdditionalText(
                units,
                new TestAdditionalText("schema/units.goql", "# a comment\n" + Unit)
            )
            .RunGenerators(compilation);

        var steps = driver.GetRunResult().Results[0].TrackedSteps;

        await Assert.That(Reasons(steps["FirstDeclarations"]).All(IsKept)).IsTrue();
        await Assert.That(Entities(driver)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Reports_what_the_replay_finds_with_its_place()
    {
        var diagnostics = Run(
            [],
            File("0002_more.goml", "alter entity Gone { add a: Int; }\n"),
            File(
                "0001_create.goml",
                "create module app;\ncreate entity User { id: Uuid @primary; }"
            ),
            Listed("create", "more")
        );

        await Assert
            .That(Errors(diagnostics))
            .IsEqualTo("Error ORM236 /work/App/migrations/0002_more.goml(1,14)");
    }

    [Test]
    public async Task Reports_what_is_left_to_decide_and_what_does_not_parse()
    {
        var undecided = Run([], File("0001_create.goml", "todo;"), Listed("create"));
        var unread = Run([], File("0001_create.goml", "create"), Listed("create"));

        await Assert
            .That(Errors(undecided))
            .IsEqualTo("Error ORM237 /work/App/migrations/0001_create.goml(1,1)");

        await Assert.That(Errors(unread)).Contains("ORM230");
    }

    // The files of a set whose order is not known say nothing that could be trusted.
    [Test]
    public async Task Does_not_replay_files_that_are_out_of_order()
    {
        var diagnostics = Run([], File("0002_create.goml", "todo;"), Listed("create"));

        await Assert.That(diagnostics.Select(x => x.Id)).DoesNotContain("ORM237");
    }

    [Test]
    public async Task Does_not_replay_with_the_checks_off()
    {
        var diagnostics = Run(
            new() { ["build_property.GoodbMigrationChecks"] = "false" },
            File("0001_create.goml", "todo;"),
            Listed("create")
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task An_edit_of_a_unit_does_not_replay()
    {
        const string Unit = "module app;\nquery all_users() { from u in User select u }\n";
        var units = new TestAdditionalText("schema/units.goql", Unit);

        var driver = Driver(
            new TestAdditionalText("schema/app.goql", Schema),
            units,
            File("0001_create.goml", "create module app;"),
            Listed("create")
        );

        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(
                units,
                new TestAdditionalText("schema/units.goql", "# a comment\n" + Unit)
            )
            .RunGenerators(compilation);

        var steps = driver.GetRunResult().Results[0].TrackedSteps;

        await Assert.That(Reasons(steps["ParseMigrations"]).All(IsKept)).IsTrue();
        await Assert.That(Reasons(steps["ReplayMigrations"]).All(IsKept)).IsTrue();
    }

    [Test]
    public async Task An_edit_of_a_migration_parses_that_one_again()
    {
        var second = File("0002_more.goml", "create module other;");

        var driver = Driver(
            File("0001_create.goml", "create module app;"),
            second,
            Listed("create", "more")
        );

        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(second, File("0002_more.goml", "todo;"))
            .RunGenerators(compilation);

        var result = driver.GetRunResult().Results[0];
        var parsed = Reasons(result.TrackedSteps["ParseMigrations"]);

        await Assert.That(parsed.Count(IsKept)).IsEqualTo(1);
        await Assert.That(parsed.Count(x => !IsKept(x))).IsEqualTo(1);
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM237");
    }

    [Test]
    public async Task A_project_without_migrations_parses_none()
    {
        var driver = Driver(new TestAdditionalText("schema/app.goql", Schema))
            .RunGenerators(CSharpCompilation.Create("Tests"));

        var result = driver.GetRunResult().Results[0];

        await Assert.That(result.TrackedSteps.ContainsKey("ParseMigrations")).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A lock that names them; its hashes are stale, which is only a warning.
    private static TestAdditionalText Listed(params string[] names) =>
        File(
            "migrations.lock",
            "goodb-migrations 1 naming=snake_case\n"
                + string.Concat(names.Select(x => $"{x} sha256:{new string('0', 64)} 1\n"))
        );

    private static string Errors(IReadOnlyList<Diagnostic> diagnostics) =>
        string.Join(
            "\n",
            diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).Select(Said)
        );

    private static string[] Entities(GeneratorDriver driver) =>
        [
            .. driver
                .GetRunResult()
                .Results[0]
                .GeneratedSources.Where(x => x.HintName.Contains(".User"))
                .Select(x => x.SourceText.ToString()),
        ];

    private static bool IsKept(IncrementalStepRunReason reason) =>
        reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged;

    private static List<IncrementalStepRunReason> Reasons(
        System.Collections.Immutable.ImmutableArray<IncrementalGeneratorRunStep> steps
    ) => [.. steps.SelectMany(x => x.Outputs).Select(x => x.Reason)];

    private static TestAdditionalText File(string name, string text) => new(Folder + name, text);

    private static GeneratorDriver Driver(params AdditionalText[] files) =>
        GeneratorTestHarness.CreateDriver(files);

    private static IReadOnlyList<Diagnostic> Run(
        Dictionary<string, string> options,
        params AdditionalText[] files
    ) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(options, files)
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics,
        ];

    private static string Said(Diagnostic diagnostic)
    {
        var place = diagnostic.Location.GetLineSpan();

        return $"{diagnostic.Severity} {diagnostic.Id} {place.Path}"
            + $"({place.StartLinePosition.Line + 1},{place.StartLinePosition.Character + 1})";
    }
}
