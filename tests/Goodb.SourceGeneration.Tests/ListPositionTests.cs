using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>List</c> with <c>index:</c> (034): what orders it, and what an insert writes in the member.</summary>
public sealed class ListPositionTests
{
    private const string Read = "query read() { from o in Owner select o { lines: { text } } }";

    private const string Add =
        "mutation add(id: Long, owner: Long) { insert Line l { l.id = id; l.owner.id = owner; l.text = \"a\"; l.small = 1 } }";

    [Test]
    public async Task A_list_is_ordered_by_its_index_and_then_by_the_key()
    {
        var generated = Filled.Generated(Schema("lines: List<Line>(index: position);"), Read);

        await Assert
            .That(Filled.Diagnostics(Schema("lines: List<Line>(index: position);"), Read))
            .IsEmpty();

        await Assert
            .That(generated)
            .Contains("ORDER BY \"lines\".\"position\" ASC, \"lines\".\"id\" ASC");
    }

    [Test]
    [Arguments("index: position", ", 0)")]
    [Arguments("index: position, start: 1", ", 1)")]
    [Arguments("index: position, start: -5", ", -5)")]
    public async Task An_insert_computes_the_position_in_its_statement(string options, string start)
    {
        var schema = Schema($"lines: List<Line>({options});");
        var generated = Filled.Generated(schema, Add);

        await Assert.That(Filled.Diagnostics(schema, Add)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Add)).IsEmpty();
        await Assert.That(generated).Contains("COALESCE((SELECT max(");
        await Assert.That(generated).Contains(start);
        await Assert.That(generated).Contains("<c>position</c> = next in owner");
    }

    [Test]
    public async Task An_insert_that_assigns_the_position_computes_nothing()
    {
        const string Assigning =
            "mutation add(id: Long, owner: Long) { insert Line l { l.id = id; l.owner.id = owner; l.text = \"a\"; l.small = 1; l.position = 3 } }";

        var schema = Schema("lines: List<Line>(index: position);");

        await Assert.That(Filled.Diagnostics(schema, Assigning)).IsEmpty();
        await Assert.That(Filled.Generated(schema, Assigning)).DoesNotContain("max(");
    }

    [Test]
    [Arguments("Short")]
    [Arguments("Int")]
    [Arguments("Long")]
    public async Task A_custom_scalar_over_a_whole_number_keeps_a_position(string type)
    {
        var schema = $$"""
            module app
            scalar Rank extending {{type}}
            entity Owner { id: Long @primary; lines: List<Line>(index: rank) }
            entity Line { id: Long @primary; owner: Owner; text: String; rank: Rank @column("line_rank"); small: Short }
            """;

        const string Units =
            "mutation add(id: Long, owner: Long) { insert Line l { l.id = id; l.owner.id = owner; l.text = \"a\"; l.small = 1 } }";

        await Assert.That(Filled.Diagnostics(schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Units)).IsEmpty();
        await Assert.That(Filled.Generated(schema, Units)).Contains("line_rank");
    }

    [Test]
    public async Task A_member_without_a_list_is_still_required()
    {
        var diagnostics = Filled.Diagnostics(Schema("lines: Bag<Line>;"), Add);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM026 ");
    }

    [Test]
    [Arguments("lines: List<Line>(index: position, order: text);", "ORM310 ", "one of them")]
    [Arguments("lines: List<Line>(index: missing);", "ORM311 ", "no member 'missing'")]
    [Arguments("lines: List<Line>(index: owner);", "ORM311 ", "is a reference")]
    [Arguments("lines: List<Line>(index: text);", "ORM311 ", "String")]
    [Arguments("lines: List<Line>(index: optional);", "ORM311 ", "optional")]
    [Arguments("lines: List<Line>(index: defaulted);", "ORM311 ", "@default")]
    [Arguments("lines: List<Line>(index: versioned);", "ORM311 ", "@concurrency")]
    [Arguments("lines: List<Line>(index: id);", "ORM311 ", "primary key")]
    [Arguments("lines: List<Line>(index: small, start: 40000);", "ORM312 ", "Short")]
    [Arguments("lines: List<Line>(index: position, start: 3000000000);", "ORM312 ", "Int")]
    [Arguments("lines: List<Line>(order: text, start: 1);", "ORM312 ", "index:")]
    [Arguments("lines: List<Line>(index: position, start: 1.5);", "ORM300 ", "whole")]
    [Arguments("lines: List<Line>(index: position, start: id);", "ORM300 ", "whole")]
    [Arguments("lines: List<Line>(index: [position, small]);", "ORM300 ", "one member")]
    [Arguments("lines: Bag<Line>(index: position);", "ORM300 ", "owner")]
    public async Task What_cannot_be_an_index_is_refused_once(
        string member,
        string number,
        string says
    )
    {
        var diagnostics = Filled.Diagnostics(Schema(member), Read);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(number);
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    [Arguments("index: note", "a Label")]
    [Arguments("index: rank, start: 40000", "a Rank, which does not hold it")]
    public async Task A_refused_member_is_said_to_be_of_the_type_that_was_written(
        string options,
        string says
    )
    {
        var diagnostics = Filled.Diagnostics(
            $$"""
            module app
            alias Label = String
            alias Rank = Short
            entity Owner { id: Long @primary; lines: List<Line>({{options}}) }
            entity Line { id: Long @primary; owner: Owner; text: String; note: Label; rank: Rank }
            """,
            Read
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    public async Task A_list_and_its_member_come_from_traits()
    {
        const string Schema = """
            module app
            trait Billed { lines: List<Line>(index: position) }
            trait Placed { position: Int }
            entity Owner extending Billed { id: Long @primary }
            entity Line extending Placed { id: Long @primary; owner: Owner; text: String; small: Short }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Add)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Add)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, Add)).Contains("COALESCE((SELECT max(");
    }

    [Test]
    public async Task A_generated_key_cannot_be_the_index()
    {
        const string Schema = """
            module app
            entity Owner { id: Long @primary; lines: List<Line>(index: id) }
            entity Line { id: Long @primary @generated; owner: Owner; text: String }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Read);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM311 ");
        await Assert.That(diagnostics[0]).Contains("@generated");
    }

    [Test]
    [Arguments("", "it has none")]
    [Arguments("left: Owner; right: Owner;", "left, right")]
    public async Task A_list_that_does_not_say_whose_elements_it_holds_is_refused(
        string references,
        string says
    )
    {
        var diagnostics = Filled.Diagnostics(
            $$"""
            module app

            entity Owner { id: Long @primary; lines: List<Line>(index: position) }
            entity Line { id: Long @primary; position: Int; {{references}} }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM313 ");
        await Assert.That(diagnostics[0]).Contains(says);
    }

    [Test]
    [Arguments(
        "one: List<Line>(index: position, owner: left); two: List<Line>(index: position, owner: right);",
        ""
    )]
    [Arguments(
        "one: List<Line>(index: position, owner: left); two: List<Line>(index: position, owner: left, start: 1);",
        ""
    )]
    [Arguments(
        "one: List<Line>(index: position, owner: left);",
        "entity Other { id: Long @primary; two: List<Line>(index: position) }"
    )]
    public async Task Two_lists_that_fill_one_member_differently_are_refused(
        string members,
        string other
    )
    {
        var reference = other.Length > 0 ? "other: Other;" : "";

        var diagnostics = Filled.Diagnostics(
            $$"""
            module app

            entity Owner { id: Long @primary; {{members}} }
            {{other}}
            entity Line { id: Long @primary; position: Int; left: Owner; right: Owner; {{reference}} }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM313 ");
    }

    [Test]
    public async Task Two_lists_that_fill_one_member_alike_are_allowed()
    {
        var schema = Schema(
            "lines: List<Line>(index: position); again: List<Line>(index: position, start: 0);"
        );

        await Assert.That(Filled.Diagnostics(schema, Add)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Add)).IsEmpty();
    }

    [Test]
    [Arguments("else discard")]
    [Arguments("else update { l.text = \"b\" }")]
    public async Task A_conflict_on_a_position_left_out_is_refused(string action)
    {
        var units =
            "mutation add(id: Long, owner: Long) { insert Line l matched by l.owner, l.position { l.id = id; l.owner.id = owner; l.text = \"a\"; l.small = 1 } "
            + $"{action} }}";

        var diagnostics = Filled.Diagnostics(
            Schema("lines: List<Line>(index: position);", "unique(owner, position);"),
            units
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM314 ");
    }

    // A key over the position would make the row of a concurrent insert be left out, and not fail.
    [Test]
    [Arguments("unique(owner, position);")]
    [Arguments("unique(owner, position, where: text != \"\");")]
    [Arguments("unique(optional, position, distinct_nulls: false);")]
    [Arguments("unique(size(position));")]
    public async Task Ignore_of_any_key_is_refused_where_a_key_is_over_a_position_left_out(
        string key
    )
    {
        var diagnostics = Filled.Diagnostics(
            Schema("lines: List<Line>(index: position);", key)
                + "\nfunction size(value: Int): Int = \"abs\"",
            Add.Replace("l.small = 1 }", "l.small = 1 } else discard")
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM314 ");
    }

    [Test]
    public async Task Ignore_of_any_key_computes_a_position_that_no_key_is_over()
    {
        var schema = Schema("lines: List<Line>(index: position);");
        var units = Add.Replace("l.small = 1 }", "l.small = 1 } else discard");

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
        await Assert.That(Filled.Generated(schema, units)).Contains("ON CONFLICT DO NOTHING");
    }

    [Test]
    [Arguments("missing")]
    [Arguments("owner")]
    [Arguments("text")]
    [Arguments("optional")]
    public async Task A_refused_index_beside_an_insert_does_not_stop_the_generator(string member)
    {
        var diagnostics = Filled.DiagnosticsOfTwoFiles(
            Schema($"lines: List<Line>(index: {member});"),
            // Complete, so that it reaches the statement.
            Add.Replace("l.small = 1", "l.small = 1 l.position = 1")
        );

        await Assert
            .That(diagnostics)
            .DoesNotContain(x => x.StartsWith("CS", System.StringComparison.Ordinal));

        await Assert
            .That(diagnostics)
            .Contains(x => x.StartsWith("ORM311 ", System.StringComparison.Ordinal));
    }

    [Test]
    public async Task An_owner_written_with_the_clock_of_the_database_is_compared_with_it()
    {
        const string Schema = """
            module app
            entity Day { at: DateTime @primary; lines: List<Line>(index: position) }
            entity Line { id: Long @primary; day: Day; position: Int }
            """;

        const string Units =
            "mutation add(id: Long) { insert Line l { l.id = id; l.day.at = now() } }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, Units)).Contains("= (now())");
    }

    // Of an entity declared twice, the first counts; a list says nothing of its position through the other.
    [Test]
    [Arguments("")]
    [Arguments("owner: Other; ")]
    public async Task A_declaration_that_is_ignored_gives_no_position_to_the_one_that_counts(
        string counted
    )
    {
        var schema = $$"""
            module app
            entity Owner { id: Long @primary; lines: List<Line>(index: position) }
            entity Other { id: Long @primary }
            entity Line { id: Long @primary; {{counted}}position: Int }
            entity Line { id: Long @primary; owner: Owner; position: Int }
            """;

        const string Units = "mutation add(id: Long) { insert Line l { l.id = id } }";

        var diagnostics = Filled.DiagnosticsOfTwoFiles(schema, Units);

        await Assert
            .That(
                diagnostics.Count(x =>
                    x.StartsWith("ORM026 ", System.StringComparison.Ordinal)
                    && x.Contains("position", System.StringComparison.Ordinal)
                )
            )
            .IsEqualTo(1);
    }

    private static string Schema(string member, string rules = "") =>
        $$"""
            module app
            entity Owner { id: Long @primary; {{member}} }
            entity Line {
              id: Long @primary
              owner: Owner
              text: String
              position: Int
              small: Short
              optional: Int?
              defaulted: Int @default(1)
              versioned: Int @concurrency
              {{(string.IsNullOrEmpty(rules) ? "" : $"rules {{ {rules} }}")}}
            }
            """;
}
