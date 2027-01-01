using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 052: <c>name: Type?</c> and <c>null</c>, where they mean something and where they are refused.</summary>
public sealed class MissingValueTests
{
    [Test]
    public async Task The_parameter_is_nullable_and_has_no_default()
    {
        var generated = UnitRun.Generated(
            "mutation m(id: Uuid, nick: String?, rating: Double?) { "
                + "update Author a where a.id == id set { a.nick = nick } }\n"
                + "query q(word: String?) { from a in Author select { word = word ?? a.name } }"
        );

        await Assert
            .That(generated)
            .Contains("M(global::System.Guid id, string? nick, double? rating, global::");
        await Assert.That(generated).Contains("Q(string? word, global::");
    }

    [Test]
    [Arguments("mutation m(id: Uuid) { update Author a where a.id == id set { a.nick = null } }")]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.editor = null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { insert Author a { a.id = id; a.name = \"x\"; a.nick = null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { insert Author a matched by a.id { a.id = id; a.name = \"x\" } "
            + "else update { a.nick = null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, nick: String?) { update Author a where a.id == id set { a.nick = a.nick ?? nick } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, extra: Double?) { update Article a where a.id == id set { a.rating += extra } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, heading: String?) { update Article a where a.id == id set { a.title = heading ?? \"x\" } }"
    )]
    [Arguments(
        "query q(word: String?) { from a in Author where a.name == (word ?? a.name) select a }"
    )]
    [Arguments(
        "query q(word: String?) { from a in Author where a.name == \"x\" || word is null select a }"
    )]
    // The whole can be null for what it reads of the row, and the parameter still cannot be why.
    [Arguments("query q(p: String?) { from a in Author where a.name == (p ?? a.nick) select a }")]
    [Arguments(
        "query q(p: String?) { from a in Author where a.name == (p is null ? a.nick : a.name) select a }"
    )]
    [Arguments(
        "function f(value: String?): String = \"f\"\n"
            + "query q(p: String?) { from a in Author where a.name == (a.nick == \"x\" ? a.nick : f(p)) select a }"
    )]
    public async Task A_missing_value_is_taken(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.name = null } }",
        "ORM065 'null': 'name' is required, and 'null' is a missing value"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.writer = null } }",
        "ORM065 'null': 'writer' is required, and 'null' is a missing value"
    )]
    [Arguments(
        "mutation m(id: Uuid, name: String?) { update Author a where a.id == id set { a.name = name } }",
        "ORM065 'name': 'name' is required, and 'name' may be missing"
    )]
    [Arguments(
        "mutation m(id: Uuid, writer: Uuid?) { update Article a where a.id == id set { a.writer.id = writer } }",
        "ORM065 'writer': 'writer' is required, and 'writer' may be missing"
    )]
    [Arguments(
        "mutation m(id: Uuid, extra: Int?) { update Article a where a.id == id set { a.words += extra } }",
        "ORM065 '+=': 'words' is required and this value can be null"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.rating += null } }",
        "ORM065 'null': 'null' is only assigned with '='"
    )]
    public async Task A_required_member_takes_no_missing_value(string unit, string expected)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments("query q(p: String?) { from a in Author where a.nick == p select a }")]
    [Arguments("query q(p: String?) { from a in Author where a.name != p select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words < p + 1 select a }")]
    [Arguments("query q(p: String?) { from a in Author where contains(a.name, p) select a }")]
    [Arguments("query q(p: String?) { from a in Author where starts_with(p, \"a\") select a }")]
    [Arguments("query q(p: String?) { from a in Author where p like \"a%\" select a }")]
    [Arguments("query q(p: String?) { from a in Author where p in [\"a\"] select a }")]
    [Arguments("query q(p: Bool?) { from a in Article where p select a }")]
    [Arguments("query q(p: Bool?) { from a in Article where a.done && p select a }")]
    [Arguments("query q(p: String?) { from a in Author let x = p; where a.name == x select a }")]
    [Arguments(
        "query q(p: String?, o: String?) { from a in Author where a.name == (p ?? o) select a }"
    )]
    [Arguments("query q(p: Int?) { from a in Article order by a.id take p select a }")]
    [Arguments("mutation m(p: String?) { delete Author a where a.name == p }")]
    [Arguments("mutation m(p: Uuid?) { delete Author a where a.id == p }")]
    public async Task It_is_neither_compared_nor_searched_for(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert
            .That(diagnostics[0])
            .Contains("'p' may be missing")
            .Or.Contains("'o' may be missing");

        // A write leaves no filter out.
        await Assert
            .That(diagnostics[0].Contains("write 'when ", StringComparison.Ordinal))
            .IsEqualTo(unit.StartsWith("query", StringComparison.Ordinal));
    }

    [Test]
    public async Task The_question_mark_and_what_leaves_it_out_are_two_things()
    {
        const string Unit =
            "query q(p: String?) { from a in Author where a.name == p when p select a }";

        var asked = UnitRun.Generated(Unit);
        var left = UnitRun.Generated(Unit.Replace("String?", "String? = null"));

        await Assert.That(asked).Contains("Q(string? p, ");
        await Assert.That(left).Contains("Q(string? p = default, ");
        await Assert
            .That(left.Replace("string? p = default", "string? p").Replace("? = null", "?"))
            .IsEqualTo(asked);
    }

    [Test]
    [Arguments("p: List<Uuid>?")]
    [Arguments("p: Set<String>?")]
    [Arguments("p: Map<String, Int>?")]
    public async Task No_collection_of_values_may_be_missing(string parameter)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q({parameter}) {{ from a in Author select a }}"
        );

        await Assert
            .That(diagnostics.Single())
            .StartsWith("ORM333 '?': 'p' is a collection of values");
    }

    [Test]
    [Arguments("is")]
    [Arguments("like")]
    [Arguments("not")]
    public async Task Null_ends_where_the_next_assignment_begins_whatever_its_row_is_named(
        string alias
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(id: Uuid) {{ update Author {alias} where {alias}.id == id "
                + $"set {{ {alias}.nick = null; {alias}.name = \"x\" }} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Only_what_says_that_a_key_is_missing_is_bound()
    {
        var generated = UnitRun.Generated(
            "entity Seat { row: Int; column: Int; rules { primary(row, column) } }\n"
                + "mutation m(id: Uuid, seat: Seat?) "
                + "{ update Author a where a.id == id && (seat is null || a.nick is null) set { a.name = \"x\" } }"
        );

        await Assert.That(generated).Contains("seat?.Row)");
        await Assert.That(generated).DoesNotContain("seat?.Column)");
    }

    // What is wrong is the declaration, and is said once also where the parameter is used.
    [Test]
    [Arguments("query q(p: List<Int>?) { from a in Article where a.words in p select a }")]
    [Arguments("query q(p: Set<String>? = null) { from a in Author select a }")]
    public async Task A_collection_that_may_be_missing_is_refused_once(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM333", StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert
            .That(diagnostics)
            .DoesNotContain(x => x.StartsWith("ORM065", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_parameter_of_another_type_is_named_as_it_is_declared()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, p: Int?) { update Author a where a.id == id set { a.nick = p } }"
        );

        await Assert.That(diagnostics.Single()).Contains("Int?");
    }

    [Test]
    [Arguments("query q() { from a in Author where a.nick ?? null == \"a\" select a }")]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.nick = a.nick ?? null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.nick = null ?? a.name } }"
    )]
    public async Task Null_elsewhere_is_refused_once(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(diagnostics.Count(x => x.Contains("'null' is a value only where")))
            .IsEqualTo(1);
        await Assert
            .That(diagnostics)
            .DoesNotContain(x => x.StartsWith("ORM024", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_function_takes_it_where_its_parameter_takes_a_missing_value()
    {
        const string functions =
            "function f(value: String?): String = \"f\"; function g(value: String): String = \"g\"\n";

        var taken = UnitRun.Diagnostics(
            functions + "query q(p: String?) { select { one = f(p); two = g(p ?? \"x\") } }"
        );
        var refused = UnitRun.Diagnostics(
            functions + "query q(p: String?) { select { one = g(p) } }"
        );

        await Assert.That(taken).IsEmpty();
        await Assert.That(refused.Single()).Contains("'value' takes no null");
    }

    [Test]
    public async Task What_overwrite_writes_over_is_required()
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Ticket { id: Int @primary @generated }\n"
                + "mutation m() { insert Ticket t { overwrite t.id = null } }"
        );

        await Assert.That(diagnostics.Single()).Contains("'id' is required, and 'null'");
    }

    [Test]
    public async Task What_a_function_that_always_answers_gives_is_compared()
    {
        const string function = "function f(value: String?): String = \"f\"\n";

        var diagnostics = UnitRun.Diagnostics(
            function + "query q(p: String?) { from a in Author where a.name == f(p) select a }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_key_of_several_columns_is_asked_whether_it_is_missing()
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Seat { row: Int; column: Int; rules { primary(row, column) } }\n"
                + "query q(seat: Seat?) { from a in Author where a.name == \"a\" || seat is null select a }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // However the value reaches the comparison: computed once and read twice, or selected by a query inside.
    [Test]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; where a.words > x && a.words < x select a }"
    )]
    [Arguments(
        "query q(p: String?) { from a in Article let x = trim(p); where a.title == x || contains(a.title, x) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; let y = x + 1; where a.words > y || a.words < y || x == 1 select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; where a.words > 0 && any(from b in Article where b.words > x && b.id == a.id) && x == 1 select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; order by a.id take 3 where a.words > x select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; order by a.id take 3 where a.words > x && a.words < x select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > max(from b in Article where b.id == a.id select p + b.words) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let m = max(from b in Article where b.id == a.id select p + b.words); where a.words > m && m > 0 select a }"
    )]
    [Arguments("query q(p: Int?) { from a in Article where a.words > (a.done ? p : 1) select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words > (a.done ? 1 : p) select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words > -p select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words > p % 2 select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words > 1 + (p * 2) select a }")]
    [Arguments("query q(p: String?) { from a in Article where a.words > length(p) select a }")]
    [Arguments("query q(p: String?) { from a in Article where a.title == lower(p) select a }")]
    [Arguments(
        "query q(p: String?) { from a in Article where a.title == upper(p) + \"x\" select a }"
    )]
    [Arguments("query q(p: String?) { from a in Article where a.title == \"x\" + p select a }")]
    [Arguments("query q(p: Bool?) { from a in Article where a.words > 0 && !(p) select a }")]
    [Arguments("query q(p: Bool?) { from a in Article where a.done == p select a }")]
    [Arguments("query q(p: Int?) { from a in Article where p in [1, 2] && a.words > 0 select a }")]
    [Arguments(
        "query q(p: String?) { from a in Article where a.title like \"x\" && ends_with(p, \"a\") select a }"
    )]
    [Arguments("query q(p: Double?) { from a in Article where a.rating > p select a }")]
    [Arguments("query q(p: Int?) { from a in Article where a.words > (p ?? p) select a }")]
    [Arguments("query q(p: DateTime?) { from a in Article where a.created < p select a }")]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > min(from b in Article where b.id == a.id select p) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > average(from b in Article where b.id == a.id select p) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > max(from b in Article let x = b.words + p; select x + 1) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > min(from b in Article select b.words * p) select a }"
    )]
    [Arguments(
        "function f(value: Int?): Int? = \"f\"; query q(p: Int?) { from a in Article where a.words > f(p) select a }"
    )]
    public async Task It_is_not_compared_through_a_value_made_of_it(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics).Contains(x => x.Contains("'p' may be missing"));
    }

    [Test]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p ?? 1; where a.words > x && a.words < x select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article let x = p + 1; where a.words > (x ?? 0) && a.words < (x ?? 9) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words < count(from b in Article select distinct b.words + p) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words < count(from b in Article let x = p + 1; order by b.id take 3 select x + x) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words < sum(from b in Article select b.words + p) select a }"
    )]
    // What a query inside filters, orders or joins by leaves no value of it missing.
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > max(from b in Article let x = p + 1; where b.words > (x ?? 0) && b.words < (x ?? 9) select b.words) select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where a.words > max(from b in Article order by b.words + p take 1 select b.words) select a }"
    )]
    // A sum and a count have a value whatever they read, also beside a member that may have none.
    [Arguments(
        "query q(p: Int?) { from a in Article where sum(from b in Article select b.words + p) + a.rating > 0 select a }"
    )]
    [Arguments(
        "query q(p: Int?) { from a in Article where count(from b in Article select distinct b.words + p) + a.rating > 0 select a }"
    )]
    public async Task A_value_that_has_one_again_is_compared(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    public async Task An_item_of_a_map_takes_no_null()
    {
        const string units =
            "entity Box { id: Int @primary; labels: Map<String, String> }\n"
            + "mutation m(id: Int) { update Box b where b.id == id set { b.labels[\"a\"] = null } }";

        var diagnostics = UnitRun.Diagnostics(units);

        await Assert
            .That(diagnostics)
            .IsEquivalentTo(["ORM065 'null': an item of a collection takes no 'null'"]);
    }

    [Test]
    public async Task A_key_of_a_map_that_may_be_missing_is_said_to_be_so()
    {
        const string units =
            "entity Box { id: Int @primary; scores: Map<Int, String> }\n"
            + "query q(p: Int?) { from b in Box where has_key(b.scores, p) select b }";

        var diagnostics = UnitRun.Diagnostics(units);

        await Assert.That(diagnostics.Single()).Contains("'p' may be missing");
    }

    [Test]
    public async Task A_key_of_another_type_that_may_be_missing_is_said_to_be_so()
    {
        const string units =
            "entity Box { id: Int @primary; scores: Map<Date, String> }\n"
            + "query q(p: Date?) { from b in Box where has_key(b.scores, p) select b }";

        var diagnostics = UnitRun.Diagnostics(units);

        await Assert.That(diagnostics.Single()).Contains("'p' may be missing");
    }

    // The check before the statements and the one after a binding stand in one method.
    [Test]
    public async Task The_parts_a_mutation_with_bindings_claims_are_named_apart()
    {
        const string schema = """
            module app

            entity Pupil { tenant: Int; id: Int; rules { primary(tenant, id) } }
            entity Slot { at: Int; id: Int; rules { primary(at, id) } }
            entity Owner { id: Int @primary }
            entity Booking {
              id: Int @primary
              tenant: Int
              at: Int
              pupil: Pupil? by (tenant shared, id)
              slot: Slot? by (at shared, id)
            }
            """;
        const string units = """
            mutation book(id: Int, tenant: Int, at: Int, pupil: Pupil?, slot: Slot?) {
              with owner = (insert Owner o { o.id = tenant })
              insert Booking b { b.id = id; b.tenant = owner; b.at = at; b.pupil = pupil; b.slot = slot }
            }
            """;

        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
    }
}
