using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>#373: a <c>unique</c> with and one without <c>distinct_nulls: false</c> over the same members.</summary>
public sealed class RepeatedUniqueTests
{
    private const string Plain = "unique(hall, code);";

    private const string Same = "unique(hall, code, distinct_nulls: false, name: \"one\");";

    [Test]
    public async Task The_one_that_the_other_makes_needless_is_a_warning_that_names_the_other()
    {
        var found = Run(Locker($"{Plain} {Same}")).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM705");
        await Assert.That(found.Severity).IsEqualTo(DiagnosticSeverity.Warning);

        await Assert
            .That(found.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo(Said("'hall', 'code'", "schema/app.goql(5)"));
    }

    [Test]
    [Arguments(Plain + " " + Same, "unique(hall, code);")]
    [Arguments(Same + " " + Plain, "unique(hall, code);")]
    // The order of the members changes no key.
    [Arguments(Plain + " unique(code, hall, distinct_nulls: false);", "unique(hall, code);")]
    // A partial one holds no row that the whole one does not.
    [Arguments("unique(hall, code, where: open); " + Same, "unique(hall, code, where: open);")]
    [Arguments(
        "unique(hall, code, where: open); unique(hall, code, where: open, distinct_nulls: false, name: \"one\");",
        "unique(hall, code, where: open);"
    )]
    // A reference and the column that holds it are one.
    [Arguments(
        "unique(room, code); unique(room.id, code, distinct_nulls: false, name: \"one\");",
        "unique(room, code);"
    )]
    public async Task It_stands_at_the_one_without_the_argument(string rules, string needless)
    {
        var schema = Locker(rules);
        var found = Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM705");

        await Assert
            .That(found.Location.SourceSpan.Start)
            .IsEqualTo(schema.IndexOf(needless, System.StringComparison.Ordinal));
    }

    [Test]
    public async Task A_unique_of_the_member_counts()
    {
        var schema = Locker("unique(code, distinct_nulls: false, name: \"one\");")
            .Replace("code: String?", "code: String? @unique", System.StringComparison.Ordinal);

        var found = Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM705");
        await Assert.That(found.GetMessage(null)).StartsWith("'@unique' over 'code' ");

        await Assert
            .That(found.Location.SourceSpan.Start)
            .IsEqualTo(schema.IndexOf("unique;", System.StringComparison.Ordinal));
    }

    [Test]
    [Arguments(Plain)]
    [Arguments(Same)]
    [Arguments(Plain + " unique(code, distinct_nulls: false);")]
    [Arguments(Plain + " unique(hall, code, distinct_nulls: true, name: \"one\");")]
    // Each of these holds something that the other does not.
    [Arguments(Plain + " unique(hall, code, distinct_nulls: false, where: open, name: \"one\");")]
    [Arguments(
        "unique(hall, code, where: open); unique(hall, code, distinct_nulls: false, where: hall > 1, name: \"one\");"
    )]
    // No 'matched by' names one with a call.
    [Arguments(Plain + " unique(hall, fold(code), distinct_nulls: false);")]
    [Arguments(Plain + " index(hall, code);")]
    public async Task Nothing_is_said_of_what_is_no_such_pair(string rules) =>
        await Assert.That(GeneratedOutput.Ids(Run(Locker(rules)))).IsEmpty();

    // Place and text are those of the pair, whichever of the entities that have both is judged.
    [Test]
    [Arguments("abstract entity", "schema/app.goql", Plain, Same, "schema/app.goql(2)", 3)]
    [Arguments("abstract entity", "schema/app.goql", Same, Plain, "schema/app.goql(3)", 2)]
    [Arguments("abstract entity", "schema/a.goql", Plain, Same, "schema/a.goql(2)", 2)]
    [Arguments("abstract entity", "schema/a.goql", Same, Plain, "schema/app.goql(2)", 2)]
    [Arguments("abstract entity", "schema/z.goql", Plain, Same, "schema/z.goql(2)", 2)]
    [Arguments("abstract entity", "schema/z.goql", Same, Plain, "schema/app.goql(2)", 2)]
    [Arguments("trait", "schema/app.goql", Plain, Same, "schema/app.goql(2)", 3)]
    [Arguments("trait", "schema/app.goql", Same, Plain, "schema/app.goql(3)", 2)]
    [Arguments("trait", "schema/a.goql", Same, Plain, "schema/app.goql(2)", 2)]
    [Arguments("trait", "schema/z.goql", Plain, Same, "schema/z.goql(2)", 2)]
    public async Task A_pair_over_two_levels_is_told_once(
        string kind,
        string pathOfBase,
        string ofBase,
        string ofMiddle,
        string needless,
        int lineOfOther
    )
    {
        const string path = "schema/app.goql";

        var declared = $"{kind} A {{ hall: Int; code: String?; rules {{ {ofBase} }} }}\n";

        var extending =
            $"abstract entity B extending A {{ open: Bool; rules {{ {ofMiddle} }} }}\n"
            + "entity C extending B { id: Int @primary }\n"
            + "entity D extending B { id: Int @primary }\n"
            + "entity Other extending A { id: Int @primary }\n";

        var files = FilesOf(pathOfBase, declared, path, extending);
        var pathOfOther = ofBase == Same ? pathOfBase : path;

        var found = GeneratedOutput
            .Run(files)
            .Diagnostics.Where(x => x.Id != "ORM032")
            .Select(x => $"{x.Id} {PlaceOf(x.Location)} {x.GetMessage(null)}");

        await Assert
            .That(found)
            .IsEquivalentTo([
                $"ORM705 {needless} {Said("'hall', 'code'", $"{pathOfOther}({lineOfOther})")}",
            ]);
    }

    [Test]
    public async Task A_pair_that_is_inherited_whole_is_told_once()
    {
        var result = Run(
            $"module app\ntrait Coded {{ hall: Int; code: String?; rules {{ {Plain} unique(code, hall, distinct_nulls: false); }} }}\n"
                + "entity A extending Coded { id: Int @primary }\nentity B extending Coded { id: Int @primary }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM705"]);
    }

    // PostgreSQL alone finds the row by either of them, so nothing depends on the database.
    [Test]
    [Arguments("PostgreSql", 0)]
    [Arguments("Sqlite", 1)]
    public async Task A_project_of_PostgreSQL_alone_is_not_told(string databases, int count)
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new Dictionary<string, string> { [TestOptionsProvider.Databases] = databases },
                new TestAdditionalText("schema/app.goql", Locker($"{Plain} {Same}"))
            )
            .RunGenerators(
                CSharpCompilation.Create("Repeated"),
                System.Threading.CancellationToken.None
            )
            .GetRunResult();

        await Assert
            .That(GeneratedOutput.Ids(result))
            .IsEquivalentTo(Enumerable.Repeat("ORM705", count));
    }

    [Test]
    public async Task The_file_is_generated_beside_the_warning()
    {
        var sources = GeneratedOutput.Sources(Run(Locker($"{Plain} {Same}")));

        await Assert.That(sources).Contains("class Locker");
        await Assert.That(sources).Contains("NULLS NOT DISTINCT");
    }

    private static string Said(string members, string other) =>
        $"'unique' over {members} is needless beside the one with 'distinct_nulls: false' at {other}, which holds all that "
        + "this one does; with both, a missing value in 'matched by' updates the row on PostgreSQL and is refused on "
        + "SQLite: keep one of the two";

    private static string PlaceOf(Location location) =>
        $"{location.GetLineSpan().Path}({location.GetLineSpan().StartLinePosition.Line + 1})";

    private static (string, string)[] FilesOf(
        string pathOfBase,
        string declared,
        string path,
        string extending
    ) =>
        path == pathOfBase
            ? [(path, $"module app\n{declared}{extending}")]
            : [(pathOfBase, $"module app\n{declared}"), (path, $"module app\n{extending}")];

    private static GeneratorDriverRunResult Run(string schema) => GeneratedOutput.Run(schema);

    private static string Locker(string rules) =>
        "module app\nfunction fold(value: String?): String? = \"lower\"\nentity Room { id: Int @primary }\n"
        + "entity Locker { id: Int @primary; hall: Int; code: String?; room: Room; open: Bool\n"
        + $"rules {{ {rules} }} }}";
}
