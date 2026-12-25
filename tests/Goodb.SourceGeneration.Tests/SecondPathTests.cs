using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A project opened through a symbolic link that lists a file by its real path hands the compiler two paths of one
/// file, which is read once.
/// </summary>
public sealed class SecondPathTests
{
    private const string Project = "/work/Link/";

    private const string Schema = "module app;\nentity A { @primary id: Int; }\n";

    private const string Units = "module app;\nquery all() { from a in A select a }\n";

    [Test]
    public async Task A_schema_given_by_two_paths_is_read_once()
    {
        var result = Run(
            ("/work/Real/schema/app.goql", null, Schema),
            ("/work/Link/schema/app.goql", null, Schema),
            ("/work/Real/queries/units.goql", null, Units),
            ("/work/Link/queries/units.goql", null, Units)
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var sources = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(sources).Contains("namespace Root.Schema.App");
        await Assert.That(sources).DoesNotContain("namespace Root.App");
    }

    // The .NET SDK gives an item from outside of the project folder a Link with its name alone.
    [Test]
    [Arguments("app.goql")]
    [Arguments(@"schema\app.goql")]
    public async Task A_second_path_whose_link_does_not_move_it_is_read_once(string link)
    {
        var result = Run(
            ("/work/Real/schema/app.goql", link, Schema),
            ("/work/Link/schema/app.goql", null, Schema)
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("/work/Common/app.goql", null, Schema)]
    [Arguments("/work/Real/myschema/app.goql", null, Schema)]
    [Arguments("/work/Real/schema/app.goql", "Shared/app.goql", Schema)]
    [Arguments(
        "/work/Real/schema/app.goql",
        null,
        "module app;\nentity A { @primary id: Long; }\n"
    )]
    public async Task Another_file_is_still_read(string path, string? link, string text)
    {
        var result = Run((path, link, text), ("/work/Link/schema/app.goql", null, Schema));

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM013");
    }

    [Test]
    public async Task A_migration_and_a_lock_given_by_two_paths_are_read_once()
    {
        const string Migration = "module app;\n";
        const string Lock = "goodb-migrations 1 naming=snake_case\n";

        var once = Run(
            ("/work/Link/migrations/0001_init.goml", null, Migration),
            ("/work/Link/migrations/migrations.lock", null, Lock)
        );

        var twice = Run(
            ("/work/Real/migrations/0001_init.goml", null, Migration),
            ("/work/Link/migrations/0001_init.goml", null, Migration),
            ("/work/Real/migrations/migrations.lock", null, Lock),
            ("/work/Link/migrations/migrations.lock", null, Lock)
        );

        await Assert
            .That(twice.Diagnostics.Select(x => x.ToString()))
            .IsEquivalentTo(once.Diagnostics.Select(x => x.ToString()));
    }

    [Test]
    public async Task A_migration_that_its_link_puts_elsewhere_is_still_read()
    {
        const string Migration = "module app;\n";

        var once = Run(("/work/Link/migrations/0001_init.goml", null, Migration));

        var moved = Run(
            ("/work/Real/migrations/0001_init.goml", "Shared/0001_init.goml", Migration),
            ("/work/Link/migrations/0001_init.goml", null, Migration)
        );

        await Assert.That(moved.Diagnostics.Length).IsGreaterThan(once.Diagnostics.Length);
    }

    private static GeneratorDriverRunResult Run(
        params (string Path, string? Link, string Text)[] files
    )
    {
        var metadata = files
            .Where(x => x.Link is not null)
            .ToDictionary(
                x => x.Path,
                x => new Dictionary<string, string>
                {
                    ["build_metadata.AdditionalFiles.Link"] = x.Link!,
                }
            );

        var options = new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = "Root",
            ["build_property.ProjectDir"] = Project,
        };

        return GeneratorTestHarness
            .CreateDriver(
                new TestOptionsProvider(options, metadata),
                [.. files.Select(x => new TestAdditionalText(x.Path, x.Text))]
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
