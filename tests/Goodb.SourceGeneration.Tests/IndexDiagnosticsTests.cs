using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What the build refuses of <c>@index</c>, of <c>@unique(where:)</c> and of their conflicts (063).</summary>
public sealed class IndexDiagnosticsTests
{
    [Test]
    [Arguments("@index(missing)", "ORM031", "missing")]
    [Arguments("@index(j)", "ORM508", "JsonText")]
    [Arguments("@index(b, b)", "ORM508", "named twice")]
    [Arguments("@index(others)", "ORM508", "no column")]
    [Arguments("@index(b, using: \"gin\")", "ORM510", "PostgreSQL alone")]
    [Arguments("@index(b, include: (s))", "ORM510", "PostgreSQL alone")]
    [Arguments("@postgres::index(b, using: \"tree\")", "ORM510", "no access method")]
    [Arguments("@postgres::index(b, s, using: \"hash\")", "ORM510", "one column")]
    [Arguments("@postgres::index(b desc, using: \"gin\")", "ORM510", "no order")]
    [Arguments("@postgres::index(b, include: (b))", "ORM510", "in the key")]
    [Arguments("@postgres::index(b, using: \"gin\", include: (s))", "ORM510", "no 'include:'")]
    [Arguments("@sqlite::index(b)", "ORM510", "")]
    [Arguments("@index(b, where: std::now() == std::now())", "ORM509", "function")]
    [Arguments("@index(b, where: other.id == 1)", "ORM509", "")]
    [Arguments("@index(b, where: session::user == s)", "ORM357", "session::user")]
    [Arguments("@index(b, name: \"n\") @index(s, name: \"n\")", "ORM032", "n")]
    [Arguments("@index(b, name: \"n\") @index(b, name: \"N\")", "ORM032", "N")]
    [Arguments("@unique(b, where: s > 0)", "ORM058", "String")]
    [Arguments("@index(b, name: \"n\" desc)", "ORM001", "desc")]
    [Arguments("@postgres::index(b, using: \"hash\" desc)", "ORM001", "desc")]
    [Arguments("@unique(b, using: \"gin\")", "ORM510", "PostgreSQL alone")]
    [Arguments("@unique(b, include: (s))", "ORM510", "PostgreSQL alone")]
    public async Task An_index_that_no_database_could_create_is_refused(
        string annotations,
        string id,
        string message
    )
    {
        var diagnostics = Diagnostics(annotations, "");

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([id]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    [Arguments("@index(b) @index(b)")]
    [Arguments("@index(b asc, s desc)")]
    [Arguments("@index(other)")]
    [Arguments("@postgres::index(tags, using: \"gin\")")]
    [Arguments("@postgres::index(b, include: s)")]
    [Arguments("@unique(b, where: s != \"\") @unique(b, where: s == \"\", name: \"n\")")]
    public async Task An_index_that_both_databases_can_be_told_of_is_accepted(string annotations)
    {
        var diagnostics = Diagnostics(annotations, "");

        await Assert.That(diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    // Nothing creates the table of an external entity (049), so an index of it would be made by no one.
    [Test]
    [Arguments("@index(code) external entity X { id: Int @primary; code: Int; }")]
    [Arguments("external entity X { id: Int @primary; code: Int @index; }")]
    [Arguments("@postgres::index(code) external entity X { id: Int @primary; code: Int; }")]
    [Arguments(
        "@index(code) trait T { code: Int; } external entity X extending T { id: Int @primary; }"
    )]
    [Arguments(
        "@index(code) abstract entity A { id: Int @primary; code: Int; } external entity X extending A { }"
    )]
    public async Task An_external_entity_takes_no_index(string declarations)
    {
        var diagnostics = Diagnostics("", declarations);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM551"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'X' is external");
    }

    // The table may have it, and 'on conflict' can be told of it.
    [Test]
    public async Task An_external_entity_takes_a_partial_unique_index()
    {
        var diagnostics = Diagnostics(
            "",
            "@unique(code, where: code > 0) external entity X { id: Int @primary; code: Int; } "
                + "mutation put_external(id: Int) { insert X x { x.id = id x.code = 1 } on conflict (x.code) ignore }"
        );

        await Assert.That(diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task A_scalar_takes_no_partial_unique_index()
    {
        var diagnostics = Diagnostics(
            "",
            "scalar Code extending String @unique(where: value != \"\");"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
    }

    // Two that would be created under one name, and say the same, are one statement.
    [Test]
    public async Task A_name_written_as_the_derived_one_makes_one_index()
    {
        var generated = string.Join(
            "\n",
            GeneratorTestHarness
                .CreateDriver(
                    new TestAdditionalText(
                        "schema/app.goql",
                        "module app; @index(b) @index(b, name: \"e_b_idx\") entity E { id: Int @primary; b: Int; }"
                    )
                )
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

        var created =
            generated.Split("CREATE INDEX IF NOT EXISTS \"e_b_idx\" ON \"app\".\"e\"").Length - 1;

        await Assert.That(created).IsEqualTo(1);
    }

    [Test]
    [Arguments("@unique(b, where: s == \"x\")", "(e.b)", null)]
    [Arguments("@unique(b, where: s == \"x\")", "(e.b) where e.s == \"x\"", null)]
    [Arguments("@unique(b) @unique(b, where: s == \"x\", name: \"x\")", "(e.b)", null)]
    [Arguments("@unique(b, where: s == \"x\") @unique(b, where: s == \"x\")", "(e.b)", null)]
    [Arguments(
        "@unique(b, where: s == \"x\") @unique(b, where: s == \"y\", name: \"y\")",
        "(e.b)",
        "ORM512"
    )]
    [Arguments(
        "@unique(b, where: s == \"x\") @unique(b, where: s == \"y\", name: \"y\")",
        "(e.b) where e.s == \"y\"",
        null
    )]
    [Arguments("@unique(b, where: s == \"x\")", "(e.b) where e.s == \"z\"", "ORM511")]
    [Arguments("@unique(b)", "(e.b) where e.s == \"x\"", "ORM514")]
    [Arguments("@index(b)", "(e.b)", "ORM090")]
    public async Task A_conflict_target_names_one_key_or_one_partial_index(
        string annotations,
        string target,
        string? id
    )
    {
        var unit =
            "mutation put(id: Int, b: Int, s: String) "
            + $"{{ insert E e {{ e.id = id e.b = b e.s = s }} on conflict {target} ignore }}";

        var diagnostics = Diagnostics(annotations, unit);

        await Assert
            .That(diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(id is null ? [] : new[] { id });
    }

    // The index is refused where it is declared, and the unit that names it says nothing more.
    [Test]
    [Arguments("@unique(b, where: s > 0)", "(e.b)", "ORM058")]
    [Arguments("@unique(b, where: missing == 1)", "(e.b)", "ORM031")]
    [Arguments("@unique(b, where: std::now() == std::now())", "(e.b)", "ORM509")]
    [Arguments("@unique(b, where: s > 0)", "(e.b) where e.s == \"x\"", "ORM058")]
    public async Task A_conflict_over_an_index_of_no_valid_condition_is_told_at_the_index(
        string annotations,
        string target,
        string id
    )
    {
        var unit =
            "mutation put(id: Int, b: Int, s: String) "
            + $"{{ insert E e {{ e.id = id e.b = b e.s = s }} on conflict {target} ignore }}";

        var diagnostics = Diagnostics(annotations, unit);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // A collection with a table of its own (048) has no column in the table of its owner, and an item has no index.
    [Test]
    [Arguments(
        "@index(names) entity X { id: Int @primary; names: Set<String>(table: \"x_names\"); }",
        "ORM508"
    )]
    [Arguments(
        "struct Place { street: String @index; } "
            + "entity X { id: Int @primary; places: List<Place>(table: \"x_places\"); }",
        "ORM413"
    )]
    [Arguments(
        "struct Place { street: String @unique(where: street != \"\"); } "
            + "entity X { id: Int @primary; places: List<Place>(table: \"x_places\"); }",
        "ORM413"
    )]
    public async Task The_table_of_a_collection_takes_no_index(string declarations, string id)
    {
        var diagnostics = Diagnostics("", declarations);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // SQLite keeps the two tables apart by a prefix, and has one set of names for their indexes: the second index would
    // be left out by 'if not exists' without a word.
    [Test]
    [Arguments("@index(b, name: \"live\")", "ORM032")]
    [Arguments("@unique(b, where: b > 0, name: \"live\")", "ORM032")]
    [Arguments("@postgres::index(b, name: \"live\")", "")]
    [Arguments("@index(b)", "")]
    public async Task Entities_of_one_name_in_two_modules_have_no_index_of_one_name(
        string annotation,
        string expected
    )
    {
        TestAdditionalText Of(string module) =>
            new(
                $"schema/{module}.goql",
                $"module {module}; {annotation} entity Ticket {{ id: Int @primary; b: Int; }}"
            );

        var diagnostics = GeneratorTestHarness
            .CreateDriver(Of("first"), Of("second"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(string.Join(' ', diagnostics.Select(x => x.Id))).IsEqualTo(expected);
    }

    private static ImmutableArray<Diagnostic> Diagnostics(string annotations, string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app;
                    entity P { id: Int @primary; }
                    {{annotations}}
                    entity E {
                      id: Int @primary;
                      b: Int;
                      s: String;
                      j: JsonText?;
                      other: P?;
                      others: Set<P>;
                      tags: List<String>;
                    }
                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
