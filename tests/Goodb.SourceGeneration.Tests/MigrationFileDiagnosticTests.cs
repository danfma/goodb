using System.Collections.Generic;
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
    private const string Schema = "module app;\nentity User { @primary id: Uuid; }\n";
    private const string Folder = "/work/App/migrations/";

    private static readonly string[] MissingLock = ["ORM234"];

    [Test]
    public async Task Reports_what_the_files_show_with_their_places()
    {
        var diagnostics = Run(
            [],
            File("0001_create.goqm", "module app;"),
            File("0003_tidy.goqm", "module app;"),
            File(
                "migrations.lock",
                "goodb-migrations 1 naming=snake_case\n<<<<<<< HEAD\n=======\n>>>>>>> main\n"
            )
        );

        await Assert
            .That(string.Join("\n", diagnostics.Select(Said)))
            .IsEqualTo(
                """
                Error ORM232 /work/App/migrations/0003_tidy.goqm(1,1)
                Error ORM234 /work/App/migrations/migrations.lock(2,1)
                """
            );
    }

    [Test]
    public async Task Warns_of_a_stale_hash()
    {
        var diagnostics = Run(
            [],
            File("0001_create.goqm", "module app;"),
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
            File("0001_create.goqm", ""),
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
        var diagnostics = Run([], File("0001_create.goqm", ""), File("0001_create.goqm", ""));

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
            File("create.goqm", ""),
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
            File("create.goqm", "")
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
        var migration = File("0001_create.goqm", "module app;");
        var driver = Driver(new TestAdditionalText("schema/app.goql", Schema), migration);
        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(migration, File("0001_create.goqm", "module other;"))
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
            File("0001_create.goqm", ""),
            File("migrations.lock", "goodb-migrations 1 naming=snake_case\n")
        );

        var compilation = CSharpCompilation.Create("Tests");
        driver = driver.RunGenerators(compilation);

        driver = driver
            .ReplaceAdditionalText(
                schema,
                new TestAdditionalText(
                    "schema/app.goql",
                    Schema + "entity Note { @primary id: Int; }"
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
