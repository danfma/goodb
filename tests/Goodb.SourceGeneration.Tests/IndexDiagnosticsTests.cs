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
    [Arguments("index(missing);", "ORM031", "missing")]
    [Arguments("index(j);", "ORM508", "JsonText")]
    [Arguments("index(b, b);", "ORM508", "named twice")]
    [Arguments("index(others);", "ORM508", "no column")]
    [Arguments("index(b, using: \"gin\");", "ORM510", "PostgreSQL alone")]
    [Arguments("index(b, include: (s));", "ORM510", "PostgreSQL alone")]
    [Arguments("postgres::index(b, using: \"tree\");", "ORM510", "no access method")]
    [Arguments("postgres::index(b, s, using: \"hash\");", "ORM510", "one column")]
    [Arguments("postgres::index(b desc, using: \"gin\");", "ORM510", "no order")]
    [Arguments("postgres::index(b, include: (b));", "ORM510", "in the key")]
    [Arguments("postgres::index(b, using: \"gin\", include: (s));", "ORM510", "no 'include:'")]
    [Arguments("sqlite::index(b);", "ORM510", "")]
    [Arguments("index(b, where: std::now() == std::now());", "ORM509", "function")]
    [Arguments("index(b, where: other.id == 1);", "ORM509", "")]
    [Arguments("index(b, where: session::user == s);", "ORM357", "session::user")]
    [Arguments("index(b, name: \"n\"); index(s, name: \"n\");", "ORM032", "n")]
    [Arguments("index(b, name: \"n\"); index(b, name: \"N\");", "ORM032", "N")]
    [Arguments("unique(b, where: s > 0);", "ORM058", "String")]
    [Arguments("index(b, name: \"n\" desc);", "ORM001", "desc")]
    [Arguments("postgres::index(b, using: \"hash\" desc);", "ORM001", "desc")]
    [Arguments("unique(b, using: \"gin\");", "ORM510", "PostgreSQL alone")]
    [Arguments("unique(b, include: (s));", "ORM510", "PostgreSQL alone")]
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
    [Arguments("index(b); index(b);")]
    [Arguments("index(b asc, s desc);")]
    [Arguments("index(other);")]
    [Arguments("postgres::index(tags, using: \"gin\");")]
    [Arguments("postgres::index(b, include: s);")]
    [Arguments("unique(b, where: s != \"\"); unique(b, where: s == \"\", name: \"n\");")]
    public async Task An_index_that_both_databases_can_be_told_of_is_accepted(string annotations)
    {
        var diagnostics = Diagnostics(annotations, "");

        await Assert.That(diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    // Nothing creates the table of an external entity (049), so an index of it would be made by no one.
    [Test]
    [Arguments("external entity X { id: Int @primary; code: Int @index; }")]
    [Arguments("external entity X { id: Int @primary; code: Int @index; }")]
    [Arguments("external entity X { id: Int @primary; code: Int @postgres::index; }")]
    [Arguments("trait T { code: Int @index; } external entity X extending T { id: Int @primary; }")]
    [Arguments(
        "abstract entity A { id: Int @primary; code: Int @index; } external entity X extending A { }"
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
            "external entity X { id: Int @primary; code: Int; rules { unique(code, where: code > 0); } } "
                + "mutation put_external(id: Int) { insert X x matched by x.code { x.id = id x.code = 1 } else discard }"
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
                        "module app; entity E { id: Int @primary; b: Int @index @index(name: \"e_b_idx\"); }"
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
    [Arguments("unique(b, where: s == \"x\");", "e.b", null)]
    [Arguments("unique(b, where: s == \"x\");", "e.b where e.s == \"x\"", null)]
    [Arguments("unique(b); unique(b, where: s == \"x\", name: \"x\");", "e.b", null)]
    [Arguments("unique(b, where: s == \"x\"); unique(b, where: s == \"x\");", "e.b", null)]
    [Arguments(
        "unique(b, where: s == \"x\"); unique(b, where: s == \"y\", name: \"y\");",
        "e.b",
        "ORM512"
    )]
    [Arguments(
        "unique(b, where: s == \"x\"); unique(b, where: s == \"y\", name: \"y\");",
        "e.b where e.s == \"y\"",
        null
    )]
    [Arguments("unique(b, where: s == \"x\");", "e.b where e.s == \"z\"", "ORM511")]
    [Arguments("unique(b);", "e.b where e.s == \"x\"", "ORM514")]
    [Arguments("index(b);", "e.b", "ORM090")]
    public async Task A_conflict_target_names_one_key_or_one_partial_index(
        string annotations,
        string target,
        string? id
    )
    {
        var unit =
            "mutation put(id: Int, b: Int, s: String) "
            + $"{{ insert E e matched by {target} {{ e.id = id e.b = b e.s = s }} else discard }}";

        var diagnostics = Diagnostics(annotations, unit);

        await Assert
            .That(diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(id is null ? [] : new[] { id });
    }

    // The index is refused where it is declared, and the unit that names it says nothing more.
    [Test]
    [Arguments("unique(b, where: s > 0);", "e.b", "ORM058")]
    [Arguments("unique(b, where: missing == 1);", "e.b", "ORM031")]
    [Arguments("unique(b, where: std::now() == std::now());", "e.b", "ORM509")]
    [Arguments("unique(b, where: s > 0);", "e.b where e.s == \"x\"", "ORM058")]
    public async Task A_conflict_over_an_index_of_no_valid_condition_is_told_at_the_index(
        string annotations,
        string target,
        string id
    )
    {
        var unit =
            "mutation put(id: Int, b: Int, s: String) "
            + $"{{ insert E e matched by {target} {{ e.id = id e.b = b e.s = s }} else discard }}";

        var diagnostics = Diagnostics(annotations, unit);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // A collection with a table of its own (048) has no column in the table of its owner, and an item has no index.
    [Test]
    [Arguments(
        "entity X { id: Int @primary; names: Set<String>(table: \"x_names\"); rules { index(names); } }",
        "ORM508"
    )]
    [Arguments(
        "record Place { street: String @index; } "
            + "entity X { id: Int @primary; places: List<Place>(table: \"x_places\"); }",
        "ORM413"
    )]
    [Arguments(
        "record Place { street: String @unique(where: street != \"\"); } "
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
    [Arguments("b: Int @index(name: \"live\");", "ORM032")]
    [Arguments("b: Int; rules { unique(b, where: b > 0, name: \"live\"); }", "ORM032")]
    [Arguments("b: Int @postgres::index(name: \"live\");", "")]
    [Arguments("b: Int @index;", "")]
    public async Task Entities_of_one_name_in_two_modules_have_no_index_of_one_name(
        string body,
        string expected
    )
    {
        TestAdditionalText Of(string module) =>
            new(
                $"schema/{module}.goql",
                $"module {module}; entity Ticket {{ id: Int @primary; {body} }}"
            );

        var diagnostics = GeneratorTestHarness
            .CreateDriver(Of("first"), Of("second"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(string.Join(' ', diagnostics.Select(x => x.Id))).IsEqualTo(expected);
    }

    // Shared columns across references and members are deduplicated at their first place, as in @unique constraints.
    [Test]
    [Arguments(
        "index(buffet, venue, starts_at desc);",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_venue_id_starts_at_idx\" ON \"app\".\"shift\" (\"buffet\", \"venue_id\", \"starts_at\" DESC)"
    )]
    [Arguments(
        "unique(buffet, venue, name, where: live);",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"shift_buffet_venue_id_name_key\" ON \"app\".\"shift\" (\"buffet\", \"venue_id\", \"name\") WHERE \"live\""
    )]
    [Arguments(
        "index(child, room);",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_child_id_room_id_idx\" ON \"app\".\"shift\" (\"buffet\", \"child_id\", \"room_id\")"
    )]
    [Arguments(
        "index(buffet, child, room);",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_child_id_room_id_idx\" ON \"app\".\"shift\" (\"buffet\", \"child_id\", \"room_id\")"
    )]
    [Arguments(
        "unique(buffet, child, room, where: live);",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"shift_buffet_child_id_room_id_key\" ON \"app\".\"shift\" (\"buffet\", \"child_id\", \"room_id\") WHERE \"live\""
    )]
    [Arguments(
        "index(buffet, starts_at, venue);",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_starts_at_venue_id_idx\" ON \"app\".\"shift\" (\"buffet\", \"starts_at\", \"venue_id\")"
    )]
    [Arguments(
        "postgres::index(child, include: (room));",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_child_id_idx\" ON \"app\".\"shift\" (\"buffet\", \"child_id\") INCLUDE (\"room_id\")"
    )]
    [Arguments(
        "postgres::index(buffet, include: (venue));",
        "CREATE INDEX IF NOT EXISTS \"shift_buffet_idx\" ON \"app\".\"shift\" (\"buffet\") INCLUDE (\"venue_id\")"
    )]
    [Arguments(
        "postgres::index(starts_at, include: (child, room));",
        "CREATE INDEX IF NOT EXISTS \"shift_starts_at_idx\" ON \"app\".\"shift\" (\"starts_at\") INCLUDE (\"buffet\", \"child_id\", \"room_id\")"
    )]
    public async Task Shared_columns_in_an_index_are_taken_once_at_their_first_place(
        string annotation,
        string expectedSql
    )
    {
        var result = RunShared(annotation, "");

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(generated).Contains(expectedSql);
    }

    [Test]
    [Arguments("index(venue, buffet);", "ORM508", "leave 'buffet' out")]
    [Arguments("index(venue, starts_at, buffet);", "ORM508", "leave 'buffet' out")]
    [Arguments("index(child, room, buffet);", "ORM508", "leave 'buffet' out")]
    [Arguments(
        "postgres::index(starts_at, include: (venue, buffet));",
        "ORM508",
        "leave 'buffet' out"
    )]
    [Arguments("postgres::index(venue, include: (buffet));", "ORM510", "in the key")]
    public async Task A_member_whose_columns_were_already_brought_is_refused(
        string annotation,
        string id,
        string message
    )
    {
        var diagnostics = RunShared(annotation, "").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([id]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    [Arguments("s.buffet, s.venue, s.name")]
    [Arguments("s.venue, s.name")]
    public async Task A_conflict_target_matches_a_partial_unique_index_with_shared_columns(
        string target
    )
    {
        var unit =
            "mutation put(id: Int, buffet: Int, venue: Venue, name: String) "
            + $"{{ insert Shift s matched by {target} {{ s.id = id s.buffet = buffet s.venue = venue s.name = name s.starts_at = 1 s.live = true }} "
            + "else discard }";

        var result = RunShared("unique(buffet, venue, name, where: live);", unit);

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains("ON CONFLICT (\"buffet\", \"venue_id\", \"name\") WHERE \"live\" DO NOTHING");
    }

    [Test]
    public async Task Two_indexes_over_the_same_deduplicated_columns_behave_as_duplicates()
    {
        var same = RunShared("index(child, room); index(buffet, child, room);", "");

        await Assert.That(same.Diagnostics.Select(x => x.ToString())).IsEmpty();

        var generated = string.Join("\n", same.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(
                generated.Split("\"shift_buffet_child_id_room_id_idx\" ON \"app\".\"shift\"").Length
                    - 1
            )
            .IsEqualTo(1);

        var clash = RunShared("index(child, room); index(buffet, child, room, where: live);", "");

        await Assert.That(clash.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
    }

    [Test]
    public async Task EnsureCreated_index_sql_guards_with_to_regclass_and_escapes_dollar_tag()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app;
                    entity T { id: Int @primary; code: String; rules { index(code, where: "code <> '$goodb$'", language: "sql", name: "ix_special'name"); } }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains(
                "DO $goodb0$ BEGIN IF to_regclass('\"app\".\"ix_special''name\"') IS NULL THEN CREATE INDEX IF NOT EXISTS \"ix_special'name\" ON \"app\".\"t\" (\"code\") WHERE (code <> '$goodb$'); END IF; END $goodb0$"
            );
    }

    private static GeneratorDriverRunResult RunShared(string rules, string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app;
                    entity Venue { buffet: Int; id: Int; rules { primary(buffet, id); } }
                    entity Child { buffet: Int; id: Int; rules { primary(buffet, id); } }
                    entity Room { buffet: Int; id: Int; rules { primary(buffet, id); } }
                    entity Shift {
                      id: Int @primary;
                      buffet: Int;
                      venue: Venue? by (buffet shared, id);
                      child: Child? by (buffet shared, id);
                      room: Room? by (buffet shared, id);
                      name: String;
                      starts_at: Int;
                      live: Bool;
                      {{(string.IsNullOrWhiteSpace(rules) ? "" : $"rules {{ {rules} }}")}}
                    }
                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static ImmutableArray<Diagnostic> Diagnostics(string rules, string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app;
                    entity P { id: Int @primary; }
                    abstract entity Base {
                      b: Int;
                      s: String;
                      j: JsonText?;
                      other: P?;
                      others: Set<P>;
                      tags: List<String>;
                    }
                    entity E extending Base {
                      id: Int @primary;
                      {{(string.IsNullOrWhiteSpace(rules) ? "" : $"rules {{ {rules} }}")}}
                    }
                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
