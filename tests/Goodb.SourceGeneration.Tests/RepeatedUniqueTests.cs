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
    public async Task The_second_declaration_is_a_warning_that_says_which_one_to_leave_out()
    {
        var found = Run(Locker($"{Plain} {Same}")).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM705");
        await Assert.That(found.Severity).IsEqualTo(DiagnosticSeverity.Warning);

        await Assert
            .That(found.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo(
                "'unique' of 'Locker' over 'hall', 'code' is declared with and without 'distinct_nulls: false', so a "
                    + "missing value in 'matched by' updates the row on PostgreSQL and is refused on SQLite; one of the two "
                    + "is enough: leave out the one without 'distinct_nulls: false', as the other holds what it does"
            );
    }

    [Test]
    [Arguments(Plain + " " + Same, "unique(hall, code, d")]
    [Arguments(Same + " " + Plain, "unique(hall, code);")]
    // The order of the members changes no key.
    [Arguments(Plain + " unique(code, hall, distinct_nulls: false);", "unique(code, hall, d")]
    // A partial one holds no row that the whole one does not.
    [Arguments("unique(hall, code, where: open); " + Same, "unique(hall, code, distinct")]
    [Arguments(
        "unique(hall, code, where: open); unique(hall, code, where: open, distinct_nulls: false, name: \"one\");",
        "unique(hall, code, where: open, d"
    )]
    // A reference and the column that holds it are one.
    [Arguments(
        "unique(room, code); unique(room.id, code, distinct_nulls: false, name: \"one\");",
        "unique(room.id"
    )]
    public async Task It_stands_at_the_second_one(string rules, string second)
    {
        var schema = Locker(rules);
        var found = Run(schema).Diagnostics.Single();

        await Assert.That(found.Id).IsEqualTo("ORM705");

        await Assert
            .That(found.Location.SourceSpan.Start)
            .IsEqualTo(schema.IndexOf(second, System.StringComparison.Ordinal));
    }

    [Test]
    public async Task A_unique_of_the_member_counts()
    {
        var schema = Locker("unique(code, distinct_nulls: false, name: \"one\");")
            .Replace("code: String?", "code: String? @unique", System.StringComparison.Ordinal);

        await Assert.That(GeneratedOutput.Ids(Run(schema))).IsEquivalentTo(["ORM705"]);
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

    // The one of the entity is the second, wherever its file stands among the others.
    [Test]
    [Arguments("trait", "schema/a.goql", "schema/z.goql", Plain, Same)]
    [Arguments("trait", "schema/z.goql", "schema/a.goql", Same, Plain)]
    [Arguments("abstract entity", "schema/a.goql", "schema/a.goql", Same, Plain)]
    [Arguments("abstract entity", "schema/z.goql", "schema/a.goql", Plain, Same)]
    [Arguments("abstract entity", "schema/z.goql", "schema/a.goql", Same, Plain)]
    public async Task One_that_is_inherited_comes_first(
        string kind,
        string pathOfBase,
        string path,
        string inherited,
        string own
    )
    {
        var declared = $"{kind} Coded {{ hall: Int; code: String?; rules {{ {inherited} }} }}\n";

        var extending =
            $"entity Locker extending Coded {{ id: Int @primary; rules {{ {own} }} }}\n"
            + "entity Plain extending Coded { id: Int @primary }\n";

        var files = FilesOf(pathOfBase, declared, path, extending);

        var found = GeneratedOutput.Run(files).Diagnostics.Where(x => x.Id != "ORM032").ToList();

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo(["ORM705"]);
        await Assert.That(found[0].Location.GetLineSpan().Path).IsEqualTo(path);
        await Assert
            .That(found[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(path == pathOfBase ? 2 : 1);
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

    // What else takes the one that is inherited has no other key, so it is not the one to leave out.
    [Test]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    public async Task One_that_others_inherit_is_changed_and_not_left_out(string kind)
    {
        var said = GeneratedOutput
            .Messages(
                Run(
                    $"module app\n{kind} Coded {{ hall: Int; code: String?; rules {{ {Plain} }} }}\n"
                        + $"entity Locker extending Coded {{ id: Int @primary; rules {{ {Same} }} }}\n"
                        + "entity Plain extending Coded { id: Int @primary }"
                )
            )
            .Single();

        await Assert
            .That(said)
            .EndsWith(
                "one of the two is enough: write 'distinct_nulls: false' in the one that is inherited, which others may "
                    + "inherit too, and leave this one out"
            );
    }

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
