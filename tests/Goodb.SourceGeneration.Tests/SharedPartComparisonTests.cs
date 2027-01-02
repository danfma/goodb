using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Where the shared parts of a key are compared with the row (040): in C# when the caller gives both values, and else
/// in the statement.
/// </summary>
public sealed class SharedPartComparisonTests
{
    private const string Schema =
        "module app\n"
        + "entity Pair { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }\n"
        + "entity Slot { at: DateTime; id: Int; rules { primary(at, id) } }\n"
        + "entity Odd { local: LocalDateTime; ratio: Double; time: Time; id: Int; rules { primary(local, ratio, time, id) } }\n"
        + "entity U { id: Int @primary; tenant_id: Int; p: Pair by (tenant_id shared, id); "
        + "q: Pair? by (tenant_id shared, id) }\n"
        + "entity V { id: Int @primary; at: DateTime; slot: Slot by (at shared, id) }\n"
        + "entity W { id: Int @primary; local: LocalDateTime; ratio: Double; time: Time; "
        + "odd: Odd by (local shared, ratio shared, time shared, id) }\n";

    private const string Check =
        "throw new global::Goodb.Abstractions.Sessions.SharedPartMismatchException(";

    private const string Marker = "goodb-shared-part|app.U|p|tenant_id|";

    [Test]
    public async Task Two_values_of_the_caller_are_compared_before_the_statement()
    {
        var generated = Generated(
            "mutation m(t: Int, p: Pair) { insert U u { u.id = 1; u.tenant_id = t; u.p = p } }"
        );

        await Assert.That(generated).Contains("if (p.TenantId != t)");
        await Assert.That(generated).Contains(Check + "\"app.U\", \"p\", \"tenant_id\");");
        await Assert
            .That(generated.IndexOf(Check, StringComparison.Ordinal))
            .IsLessThan(generated.IndexOf("SqlStatement(", StringComparison.Ordinal));

        await Assert.That(generated).DoesNotContain("goodb-shared-part");
    }

    [Test]
    public async Task A_value_that_only_the_row_holds_is_compared_by_the_statement_of_each_dialect()
    {
        var generated = Generated(
            "mutation m(p: Pair) { update U u where u.id == 1 set { u.p = p } }"
        );

        await Assert.That(generated).DoesNotContain(Check);
        await Assert.That(generated).Contains($"CAST(concat('{Marker}') AS boolean)");
        await Assert.That(generated).Contains($"goodb_shared_part_mismatch('{Marker}')");
    }

    [Test]
    [Arguments("mutation m() { update U u where u.id == 1 set { u.q = u.p } }")]
    [Arguments("mutation m(n: Int) { update U u where u.id == 1 set { u.tenant_id = n } }")]
    public async Task A_key_that_cannot_differ_is_not_compared(string unit)
    {
        var generated = Generated(unit);

        await Assert.That(generated).Contains("UPDATE");
        await Assert.That(generated).DoesNotContain("goodb-shared-part");
        await Assert.That(generated).DoesNotContain(Check);
    }

    // A 'where' that fixes the shared part with '==' gives the value that the row holds, so C# has both.
    [Test]
    [Arguments("t: Int", "u.tenant_id == t")]
    [Arguments("t: Int", "u.id == 1 && u.tenant_id == t")]
    [Arguments("t: Int", "t == u.tenant_id")]
    [Arguments("t: Int", "(u.id == 1 && (u.tenant_id == t))")]
    public async Task A_shared_part_that_the_where_fixes_is_compared_before_the_statement(
        string parameters,
        string condition
    )
    {
        var generated = Generated(
            $"mutation m({parameters}, p: Pair) {{ update U u where {condition} set {{ u.p = p }} }}"
        );

        await ComparedInCSharp(generated, "p.TenantId != t");
    }

    [Test]
    [Arguments("mutation m(p: Pair) { update U u where u.tenant_id == 7 set { u.p = p } }", "7")]
    [Arguments(
        "mutation m(p: Pair, s: Pair) { update U u where u.p == s set { u.q = p } }",
        "s.TenantId"
    )]
    [Arguments(
        "session tenant: Int\nmutation m(p: Pair) { update U u where u.tenant_id == session.tenant set { u.p = p } }",
        "__appSessionValues.Tenant"
    )]
    [Arguments(
        "mutation m(p: Pair, t: Int) { update U u where u.id == 1 where u.tenant_id == t set { u.p = p } returning one u }",
        "t"
    )]
    public async Task A_value_that_the_where_takes_from_the_caller_is_known(
        string unit,
        string fixedValue
    )
    {
        var generated = Generated(unit);

        await ComparedInCSharp(generated, $"p.TenantId != {fixedValue}");
    }

    [Test]
    public async Task A_shared_reference_that_the_where_fixes_by_its_key_is_known()
    {
        var generated = Generated(
            "entity Tenant { id: Int @primary }\n"
                + "entity Locker { holder: Tenant; id: Int; rules { primary(holder, id) } }\n"
                + "entity K { id: Int @primary; holder: Tenant; locker: Locker by (holder shared, id) }\n"
                + "mutation m(t: Int, l: Locker) { update K k where k.holder.id == t && k.id == 1 set { k.locker = l } }"
        );

        await ComparedInCSharp(generated, "l.HolderId != t");
    }

    [Test]
    [Arguments("t: Int", "u.id == 1 || u.tenant_id == t")]
    [Arguments("t: Int", "u.tenant_id != t")]
    [Arguments("t: Int", "u.tenant_id >= t")]
    [Arguments("t: Int", "u.tenant_id == t + 0")]
    [Arguments("t: Long", "u.tenant_id == t")]
    [Arguments("t: Int", "u.id == t")]
    public async Task A_where_that_does_not_fix_the_shared_part_leaves_it_to_the_statement(
        string parameters,
        string condition
    )
    {
        var generated = Generated(
            $"mutation m({parameters}, p: Pair) {{ update U u where {condition} set {{ u.p = p }} }}"
        );

        await LeftToTheStatement(generated);
    }

    // SQL finds no row for a NULL, where C# would call it another tenant.
    [Test]
    public async Task A_binding_that_may_be_null_does_not_make_the_value_known()
    {
        var generated = Generated(
            "entity N { id: Int @primary; tenant: Int? }\n"
                + "mutation m(p: Pair) { atomic { with held = (update N n where n.id == 1 set { n.tenant = n.tenant } returning one n.tenant); "
                + "update U u where u.tenant_id == held set { u.p = p } } }"
        );

        await LeftToTheStatement(generated);
    }

    // The column compares as its type does, and 'citext' finds what C# calls another text.
    [Test]
    public async Task A_text_in_a_column_of_another_type_is_left_to_the_database()
    {
        var generated = Generated(
            "entity Shelf { code: String @postgres::column_type(\"public.citext\"); id: Int; rules { primary(code, id) } }\n"
                + "entity Item { id: Int @primary; code: String @postgres::column_type(\"public.citext\"); shelf: Shelf by (code shared, id) }\n"
                + "mutation m(c: String, s: Shelf) { update Item i where i.code == c set { i.shelf = s } }"
        );

        await LeftToTheStatement(generated);
    }

    // The text of the member is linked to the value through a column that compares without regard to case.
    [Test]
    public async Task A_value_that_reaches_the_member_through_a_column_of_another_type_is_left_to_the_database()
    {
        var generated = Generated(
            "entity Shelf { code: String; id: Int; rules { primary(code, id) } }\n"
                + "entity Label { id: Int @primary; code: String @postgres::column_type(\"public.citext\") }\n"
                + "entity Item { id: Int @primary; code: String; shelf: Shelf by (code shared, id); label: Label }\n"
                + "mutation m(c: String, s: Shelf) { update Item i "
                + "where i.code == i.label.code && i.label.code == c set { i.shelf = s } }"
        );

        await LeftToTheStatement(generated);
    }

    // The row that conflicts holds, in every column of the conflict key, what the insert writes there.
    [Test]
    public async Task A_shared_part_in_the_conflict_key_is_compared_before_the_statement()
    {
        var generated = Generated(
            "entity A { id: String @primary; tenant_id: Int; p: Pair by (tenant_id shared, id); rules { unique(tenant_id, id) } }\n"
                + "mutation m(t: Int, p: Pair, other: Pair) { insert A a matched by a.tenant_id, a.id { a.id = \"1\"; a.tenant_id = t; a.p = p } "
                + "else update { a.p = other } }"
        );

        await ComparedInCSharp(generated, "other.TenantId != t");
    }

    [Test]
    public async Task A_shared_part_outside_the_conflict_key_is_compared_by_the_statement()
    {
        var generated = Generated(
            "mutation m(t: Int, p: Pair, other: Pair) { insert U u matched by u.id { u.id = 1; u.tenant_id = t; u.p = p } "
                + "else update { u.p = other } }"
        );

        await Assert.That(generated).Contains("goodb-shared-part");
        await Assert.That(generated).DoesNotContain("if (other.TenantId != t)");
    }

    [Test]
    public async Task A_key_of_a_binding_is_compared_after_it_and_what_the_caller_gives_before_it()
    {
        var generated = Generated(
            "mutation m(t: Int, p: Pair) { atomic { "
                + "with made = (insert Pair x { x.tenant_id = t + 0; x.id = 1 }); "
                + "with first = (insert U u { u.id = 1; u.tenant_id = t; u.p = p }); "
                + "insert U u { u.id = 2; u.tenant_id = t; u.p = made } } }"
        );

        var transaction = generated.IndexOf(
            "JoinOrBeginTransactionAsync",
            StringComparison.Ordinal
        );

        await Assert
            .That(generated.IndexOf("if (p.TenantId != t)", StringComparison.Ordinal))
            .IsLessThan(transaction);

        await Assert
            .That(generated.IndexOf("if (made.TenantId != t)", StringComparison.Ordinal))
            .IsGreaterThan(transaction);
    }

    // The caller gave both, and the comparison is still made after the insert, as before (053).
    [Test]
    public async Task A_key_of_a_binding_that_the_caller_gave_is_still_compared_after_it()
    {
        var generated = Generated(
            "mutation m(s: Int, t: Int) { atomic { "
                + "with made = (insert Pair x { x.tenant_id = s; x.id = 1 }); "
                + "insert U u { u.id = 2; u.tenant_id = t; u.p = made } } }"
        );

        await Assert.That(generated).DoesNotContain("ExecuteBatchAsync(");
        await Assert
            .That(generated.IndexOf("if (made.TenantId != t)", StringComparison.Ordinal))
            .IsGreaterThan(
                generated.IndexOf("JoinOrBeginTransactionAsync", StringComparison.Ordinal)
            );
    }

    // The comparison of the last statement waits for a binding of an earlier run: it still follows the statement before it.
    [Test]
    public async Task A_comparison_that_waits_is_not_made_before_the_statements_it_followed()
    {
        var generated = Generated(
            "mutation m(s: Int, t: Int, t2: Int) { atomic { "
                + "with made = (insert Pair x { x.tenant_id = s; x.id = 1 }); "
                + "with first = (insert U u { u.id = 1; u.tenant_id = t; u.p = made }); "
                + "insert U u { u.id = 2; u.tenant_id = t2; u.p = made } } }"
        );

        await Assert.That(generated).DoesNotContain("ExecuteBatchAsync(");
    }

    [Test]
    public async Task A_part_that_is_the_same_value_on_both_sides_is_not_compared()
    {
        var generated = Generated(
            "mutation m(t: Int) { "
                + "with made = (insert Pair x { x.tenant_id = t; x.id = 1 }); "
                + "insert U u { u.id = 2; u.tenant_id = t; u.p = made } }"
        );

        await Assert.That(generated).DoesNotContain(Check);
        await Assert.That(generated).Contains("ExecuteBatchAsync(");
    }

    [Test]
    public async Task A_date_and_a_number_are_compared_as_the_database_holds_them()
    {
        var generated = Generated(
            "mutation a(at: DateTime, s: Slot) { insert V v { v.id = 1; v.at = at; v.slot = s } }\n"
                + "mutation b(l: LocalDateTime, r: Double, t: Time, o: Odd) "
                + "{ insert W w { w.id = 1; w.local = l; w.ratio = r; w.time = t; w.odd = o } }"
        );

        await Assert
            .That(generated)
            .Contains(
                "UtcInstant.From(s.At) != global::Goodb.Abstractions.Mapping.UtcInstant.From(at)"
            );

        await Assert
            .That(generated)
            .Contains(
                "WallClockDateTime.From(o.Local) != global::Goodb.Abstractions.Mapping.WallClockDateTime.From(l)"
            );

        await Assert.That(generated).Contains("!o.Ratio.Equals(r)");
        await Assert
            .That(generated)
            .Contains("o.Time.Ticks / global::System.TimeSpan.TicksPerMicrosecond");
    }

    [Test]
    [Arguments(
        "mutation m(at: DateTime, s: Slot) { insert V v { v.id = 1; v.at = at; v.slot = s } }"
    )]
    [Arguments(
        "mutation m(l: LocalDateTime, r: Double, t: Time, o: Odd) "
            + "{ insert W w { w.id = 1; w.local = l; w.ratio = r; w.time = t; w.odd = o } }"
    )]
    [Arguments(
        "mutation m(p: Pair) { update U u where u.id == 1 set { u.tenant_id = 2; u.p = p } }"
    )]
    [Arguments(
        "mutation m(p: Pair) { update U u where u.id == 1 set { u.p = p } returning one u }"
    )]
    public async Task What_compares_the_shared_parts_compiles(string unit)
    {
        var errors = GeneratedCodeCompilation.Errors(Schema + unit, string.Empty);

        await Assert.That(string.Join("\n", errors)).IsEmpty();
    }

    // The key of the target carries no tenant here, so there is nothing to compare: the foreign key holds the row.
    [Test]
    [Arguments("mutation m(d: Desk) { update B b where b.id == 1 set { b.desk = d } }")]
    [Arguments("mutation m() { update B b where b.id == 1 set { b.desk = b.spare } }")]
    [Arguments(
        "mutation m() { with made = (insert Desk d { d.a = 1; d.b = 1; d.tenant_id = 1 }); "
            + "insert B b { b.id = 1; b.tenant_id = 1; b.desk = made } }"
    )]
    public async Task A_shared_part_that_the_key_does_not_carry_is_not_compared(string unit)
    {
        var generated = Generated(
            "entity Desk { a: Int; b: Int; tenant_id: Int; rules { primary(a, b); unique(tenant_id, a, b) } }\n"
                + "entity B { id: Int @primary; tenant_id: Int; desk: Desk? by (tenant_id shared, a, b); spare: Desk? }\n"
                + unit
        );

        await Assert.That(generated).DoesNotContain("goodb-shared-part");
        await Assert.That(generated).DoesNotContain(Check);
    }

    [Test]
    public async Task A_shared_member_that_an_insert_positions_is_compared_with_the_position()
    {
        var generated = Generated(
            "entity Line { id: Int @primary; box: Box; tenant_id: Int; p: Pair by (tenant_id shared, id) }\n"
                + "entity Box { id: Int @primary; lines: List<Line>(index: tenant_id) }\n"
                + "mutation m(p: Pair) { insert Line l { l.id = 1; l.box.id = 1; l.p = p } }"
        );

        await Assert.That(generated).Contains("goodb-shared-part|app.Line|p|tenant_id|");
    }

    [Test]
    public async Task A_shared_member_with_a_default_that_is_refused_stops_no_generator()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    Schema
                        + "entity D { id: Int @primary; tenant_id: Int @default(\"x\"); p: Pair by (tenant_id shared, id) }\n"
                        + "mutation m(p: Pair) { insert D d { d.id = 1; d.p = p } }"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    // A member of a record (055) is a value of the caller, whatever the statement takes from it.
    [Test]
    [Arguments(
        "mutation m(t: Int, r: R) { insert U u { u.id = 1; u.tenant_id = t; u.p = r.p } }",
        "r.P.TenantId != t"
    )]
    [Arguments(
        "mutation m(r: R) { insert U u { u.id = 1; u.tenant_id = r.t; u.p = r.p } }",
        "r.P.TenantId != r.T"
    )]
    [Arguments(
        "mutation m(p: Pair, r: R) { insert U u { u.id = 1; u.tenant_id = r.t; u.p = p } }",
        "p.TenantId != r.T"
    )]
    [Arguments(
        "mutation m(p: Pair, r: R) { insert U u { u.id = 1; u.tenant_id = r.small; u.p = p } }",
        "p.TenantId != r.Small"
    )]
    [Arguments(
        "mutation m(r: R) { update U u where u.id == 1 && u.tenant_id == r.t set { u.p = r.p } }",
        "r.P.TenantId != r.T"
    )]
    [Arguments(
        "mutation m(r: R) { insert C c matched by c.tenant_id, c.id { c.tenant_id = r.t; c.id = 1; c.p = r.p } "
            + "else update { c.p = r.other } }",
        "r.Other.TenantId != r.T"
    )]
    [Arguments(
        "mutation m(t: Int, rows: List<R>) { insert U u from row in rows { u.id = row.t; u.tenant_id = t; u.p = row.p } }",
        "__item.P.TenantId != t"
    )]
    [Arguments(
        "mutation m(p: Pair, rows: List<R>) { insert U u from row in rows { u.id = 1; u.tenant_id = row.t; u.p = p } }",
        "p.TenantId != __item.T"
    )]
    [Arguments(
        "mutation m(p: Pair, rows: List<R>) { insert C c from row in rows matched by c.tenant_id, c.id { c.tenant_id = row.t; c.id = 1; c.p = row.p } "
            + "else update { c.p = p } }",
        "p.TenantId != __item.T"
    )]
    [Arguments(
        "mutation m(t: Int, r: R) { insert U u { u.id = 1; u.tenant_id = t; u.p = r.p; u.q = r.q } }",
        "r.Q?.TenantId is { } __claimed0 && __claimed0 != t"
    )]
    public async Task A_member_of_a_record_is_compared_before_the_statement(
        string unit,
        string difference
    )
    {
        var generated = Generated(
            "entity C { tenant_id: Int; id: Int; p: Pair by (tenant_id shared, id); rules { primary(tenant_id, id) } }\n"
                + "record R { t: Int; small: Short; p: Pair; other: Pair; q: Pair? }\n"
                + unit
        );

        await ComparedInCSharp(generated, difference);
    }

    [Test]
    [Arguments("mutation m(r: R) { insert U u { u.id = 1; u.tenant_id = r.t + 1; u.p = r.p } }")]
    [Arguments("mutation m(r: R) { update U u where u.id == 1 set { u.p = r.p } }")]
    public async Task A_value_that_only_the_database_knows_stays_in_the_statement(string unit)
    {
        var generated = Generated("record R { t: Int; p: Pair }\n" + unit);

        await LeftToTheStatement(generated);
    }

    [Test]
    [Arguments(
        "mutation m(r: R) { insert S s { s.id = 1; s.p = r.p } }",
        "r.P.TenantId != __appSessionValues.Tenant"
    )]
    [Arguments(
        "mutation m(rows: List<R>) { insert S s from row in rows { s.id = row.t; s.p = row.p } }",
        "__item.P.TenantId != __appSessionValues.Tenant"
    )]
    public async Task A_member_of_a_record_is_compared_with_a_session_value_before_the_statement(
        string unit,
        string difference
    )
    {
        var generated = Generated(
            "session tenant: Int\n"
                + "entity S { id: Int @primary; tenant_id: Int @default(session.tenant); p: Pair by (tenant_id shared, id) }\n"
                + "record R { t: Int; p: Pair }\n"
                + unit
        );

        await ComparedInCSharp(generated, difference);
    }

    [Test]
    public async Task A_member_of_a_record_in_an_atomic_block_is_compared_before_the_transaction()
    {
        var generated = Generated(
            "record R { t: Int; p: Pair }\n"
                + "mutation m(t: Int, rows: List<R>) { atomic { "
                + "with made = (insert Pair x { x.tenant_id = t + 0; x.id = 1 }); "
                + "insert U u from row in rows { u.id = row.t; u.tenant_id = t; u.p = row.p } "
                + "returning u.id } }"
        );

        await ComparedInCSharp(generated, "__item.P.TenantId != t");

        await Assert
            .That(generated.IndexOf("if (__item.P.TenantId != t)", StringComparison.Ordinal))
            .IsLessThan(generated.IndexOf("JoinOrBeginTransactionAsync", StringComparison.Ordinal));
    }

    // What is compared is what is bound: the value of the converter, an instant or the ticks of a time.
    [Test]
    [Arguments(
        "mutation m(r: R) { insert X x { x.id = 1; x.tenant = r.tenant; x.held = r.held } }"
    )]
    [Arguments(
        "mutation m(rows: List<R>) { insert X x from r in rows { x.id = 1; x.tenant = r.tenant; x.held = r.held } }"
    )]
    [Arguments(
        "mutation m(rows: List<R>) { insert V v from r in rows { v.id = 1; v.at = r.at; v.slot = r.slot } }"
    )]
    [Arguments(
        "mutation m(rows: List<R>) { insert W w from r in rows "
            + "{ w.id = 1; w.local = r.local; w.ratio = r.ratio; w.time = r.time; w.odd = r.odd } }"
    )]
    public async Task The_comparison_of_a_member_of_a_record_compiles_for_every_type(string unit)
    {
        var goql =
            Schema
            + "scalar Tenant extending Int @csharp(\"Domain.Tenant\", converter: \"Domain.TenantConverter\")\n"
            + "entity Held { tenant: Tenant; id: Int; rules { primary(tenant, id) } }\n"
            + "entity X { id: Int @primary; tenant: Tenant; held: Held? by (tenant shared, id) }\n"
            + "record R { tenant: Tenant; held: Held?; at: DateTime; slot: Slot; "
            + "local: LocalDateTime; ratio: Float; time: Time; odd: Odd }\n"
            + unit;

        const string Domain = """
            namespace Domain;

            public readonly record struct Tenant(int Value);

            public sealed class TenantConverter
                : global::Goodb.Abstractions.Mapping.IDatabaseConverter<Tenant, int>
            {
                public static int ToDatabase(Tenant value) => value.Value;

                public static Tenant FromDatabase(int value) => new(value);
            }
            """;

        await Assert.That(GeneratedCodeCompilation.Errors(goql, Domain)).IsEmpty();
    }

    // When a shared part of a record or list item waits for a binding, the check runs after the statement and forbids commit (070).
    [Test]
    [Arguments(
        "mutation m(t: Int, r: R) { atomic { "
            + "with made = (insert Pair x { x.tenant_id = t + 0; x.id = 1 }); "
            + "insert U u { u.id = 1; u.tenant_id = r.t; u.p = made } } }",
        "if (made.TenantId != r.T)"
    )]
    [Arguments(
        "mutation m(t: Int, rows: List<R>) { atomic { "
            + "with made = (insert Pair x { x.tenant_id = t + 0; x.id = 1 }); "
            + "insert U u from row in rows { u.id = row.t; u.tenant_id = row.t; u.p = made } } }",
        "if (made.TenantId != __item.T)"
    )]
    public async Task A_member_of_a_record_compared_with_a_binding_forbids_commit_after_the_statement(
        string unit,
        string condition
    )
    {
        var generated = Generated("record R { t: Int; p: Pair }\n" + unit);

        await Assert.That(generated).Contains(condition);
        await Assert.That(generated).Contains("ForbidCommit();");

        await Assert
            .That(generated.IndexOf(condition, StringComparison.Ordinal))
            .IsGreaterThan(generated.IndexOf("ExecuteCommandAsync(", StringComparison.Ordinal));

        await Assert
            .That(generated.IndexOf("ForbidCommit();", StringComparison.Ordinal))
            .IsGreaterThan(generated.IndexOf(condition, StringComparison.Ordinal));
    }

    // A list item check passes its zero-based position and list parameter; non-item checks keep the plain constructor.
    [Test]
    [Arguments(
        "mutation m(t: Int, rows: List<R>) { insert U u from row in rows { u.id = row.t; u.tenant_id = t; u.p = row.p } }",
        "rows"
    )]
    [Arguments(
        "mutation m(p: Pair, rows: List<R>) { insert U u from row in rows { u.id = 1; u.tenant_id = row.t; u.p = p } }",
        "rows"
    )]
    [Arguments(
        "mutation m(rows: List<R>) { insert U u from row in rows { u.id = 1; u.tenant_id = row.t; u.p = row.p } }",
        "rows"
    )]
    [Arguments(
        "mutation m(t: Int, params: List<R>) { insert U u from row in params { u.id = row.t; u.tenant_id = t; u.p = row.p } }",
        "@params"
    )]
    [Arguments(
        "mutation m(t: Int, rows: List<R>) { atomic { "
            + "with made = (insert Pair x { x.tenant_id = t + 0; x.id = 1 }); "
            + "insert U u from row in rows { u.id = row.t; u.tenant_id = row.t; u.p = made } } }",
        "rows"
    )]
    public async Task A_list_item_comparison_passes_its_position_and_parameter(
        string unit,
        string parameterIdentifier
    )
    {
        var goql = Schema + "record R { t: Int; p: Pair }\n" + unit;
        var generated = Generated("record R { t: Int; p: Pair }\n" + unit);

        await Assert
            .That(generated)
            .Contains(
                Check + $"\"app.U\", \"p\", \"tenant_id\", __at, nameof({parameterIdentifier}));"
            );

        await Assert.That(GeneratedCodeCompilation.Errors(goql, string.Empty)).IsEmpty();
    }

    [Test]
    public async Task A_list_insert_whose_shared_part_is_not_of_the_items_keeps_the_plain_exception()
    {
        var generated = Generated(
            "record R { t: Int }\n"
                + "mutation m(t: Int, p: Pair, rows: List<R>) { insert U u from row in rows { u.id = row.t; u.tenant_id = t; u.p = p } }"
        );

        await Assert.That(generated).Contains(Check + "\"app.U\", \"p\", \"tenant_id\");");
        await Assert.That(generated).DoesNotContain(Check + "\"app.U\", \"p\", \"tenant_id\",");
    }

    // A key copied from another reference carries the source's shared column even when the target's PK is one column
    // (or composite without the shared column), across update, upsert, and list upsert (040, 086).
    [Test]
    [Arguments(
        "mutation m(id: Int) { update Transfer t where t.id == id set { t.course = t.origin_course } }",
        "goodb-shared-part|app.Transfer|course|tenant_id|"
    )]
    [Arguments(
        "mutation m(id: Int, moved: Int) { update Transfer t where t.id == id set { t.tenant_id = moved; t.course = t.course } }",
        "goodb-shared-part|app.Transfer|course|tenant_id|"
    )]
    [Arguments(
        "mutation m(id: Int, tenant: Int, origin: Int) { insert Transfer t matched by t.id { t.id = id; t.tenant_id = tenant; t.origin_tenant = origin } else update { t.course = t.origin_course } }",
        "goodb-shared-part|app.Transfer|course|tenant_id|"
    )]
    [Arguments(
        "mutation m(rows: List<Row>) { insert Transfer t from row in rows matched by t.id { t.id = row.id; t.tenant_id = row.tenant_id; t.origin_tenant = row.origin_tenant } else update { t.course = t.origin_course } }",
        "goodb-shared-part|app.Transfer|course|tenant_id|"
    )]
    [Arguments(
        "mutation m(id: Int) { update Booking b where b.id == id set { b.desk = b.origin_desk } }",
        "goodb-shared-part|app.Booking|desk|tenant_id|"
    )]
    [Arguments(
        "mutation m(id: Int, tenant: Int, origin: Int) { insert Booking b matched by b.id { b.id = id; b.tenant_id = tenant; b.origin_tenant = origin } else update { b.desk = b.origin_desk } }",
        "goodb-shared-part|app.Booking|desk|tenant_id|"
    )]
    public async Task A_key_copied_from_another_reference_compares_its_shared_part_even_when_outside_the_primary_key(
        string unit,
        string expectedMarker
    )
    {
        const string CopySchema =
            "entity Course { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }\n"
            + "entity Transfer { id: Int @primary; tenant_id: Int; origin_tenant: Int; "
            + "course: Course? by (tenant_id shared, id); "
            + "origin_course: Course? by (tenant_id shared with origin_tenant, id) }\n"
            + "record Row { id: Int; tenant_id: Int; origin_tenant: Int }\n"
            + "entity Desk { floor: Int; number: Int; tenant_id: Int; rules { primary(floor, number); unique(tenant_id, floor, number) } }\n"
            + "entity Booking { id: Int @primary; tenant_id: Int; origin_tenant: Int; "
            + "desk: Desk? by (tenant_id shared, floor, number); "
            + "origin_desk: Desk? by (tenant_id shared with origin_tenant, floor, number); "
            + "spare: Desk? }\n";

        var generated = Generated(CopySchema + unit);

        await Assert.That(generated).Contains(expectedMarker);

        await Assert
            .That(GeneratedCodeCompilation.Errors(Schema + CopySchema + unit, string.Empty))
            .IsEmpty();
    }

    [Test]
    public async Task Copying_a_single_pk_reference_to_itself_without_changing_the_shared_member_is_not_compared()
    {
        const string CopySchema =
            "entity Course { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }\n"
            + "entity Transfer { id: Int @primary; tenant_id: Int; course: Course? by (tenant_id shared, id) }\n"
            + "mutation m(id: Int) { update Transfer t where t.id == id set { t.course = t.course } }\n";

        var generated = Generated(CopySchema);

        await Assert.That(generated).DoesNotContain("goodb-shared-part");
        await Assert.That(generated).DoesNotContain(Check);
    }

    [Test]
    [Arguments(
        "mutation m(t: Int, r: Room by (tenant_id, code)) { insert Stay s { s.id = 1; s.tenant_id = t; s.room = r } }",
        "r.TenantId != t"
    )]
    [Arguments(
        "mutation m(t: Int, r: Room by (tenant_id, code)) { insert Stay s { s.id = 1; s.tenant_id = t; s.room = (r) } }",
        "r.TenantId != t"
    )]
    [Arguments(
        "mutation m(t: Int, r: Room by (tenant_id, code)) { update Stay s where s.tenant_id == t && s.id == 1 set { s.room = r } }",
        "r.TenantId != t"
    )]
    [Arguments(
        "mutation m(t: Int, r: Room by (tenant_id, code), other: Room by (tenant_id, code)) { insert Stay s matched by s.tenant_id, s.id { s.id = 1; s.tenant_id = t; s.room = r } else update { s.room = other } }",
        "other.TenantId != t"
    )]
    [Arguments(
        "mutation m(rows: List<StayRow>) { insert Stay s from row in rows { s.id = row.id; s.tenant_id = row.tenant_id; s.room = row.room } }",
        "__item.Room.TenantId != __item.TenantId"
    )]
    [Arguments(
        "mutation m(t: Int, s: Int) { atomic { with made = (insert Pair x { x.tenant_id = s; x.id = 1 }); insert U u { u.id = 1; u.tenant_id = t; u.p = (made) } } }",
        "made.TenantId != t"
    )]
    [Arguments(
        "mutation m(t: Int, s: Int) { atomic { with made = (insert Pair x { x.tenant_id = s; x.id = 1 }); update U u where u.tenant_id == t && u.id == 1 set { u.p = made } } }",
        "made.TenantId != t"
    )]
    [Arguments(
        "mutation m(t: Int, s: Int, p: Pair) { atomic { with made = (insert Pair x { x.tenant_id = s; x.id = 1 }); insert C c matched by c.tenant_id, c.id { c.tenant_id = t; c.id = 1; c.p = p } else update { c.p = made } } }",
        "made.TenantId != t"
    )]
    public async Task Shared_part_checks_hold_for_alternate_keys_parenthesized_values_and_with_bindings(
        string unit,
        string difference
    )
    {
        const string ExtraSchema =
            "entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }\n"
            + "entity Stay { id: Int; tenant_id: Int; room: Room by (tenant_id shared, code); rules { primary(tenant_id, id) } }\n"
            + "record StayRow { id: Int; tenant_id: Int; room: Room by (tenant_id, code) }\n"
            + "entity C { tenant_id: Int; id: Int; p: Pair by (tenant_id shared, id); rules { primary(tenant_id, id) } }\n";

        var generated = Generated(ExtraSchema + unit);

        await Assert.That(generated).Contains($"if ({difference})");
        await Assert.That(generated).Contains(Check);

        await Assert
            .That(GeneratedCodeCompilation.Errors(Schema + ExtraSchema + unit, string.Empty))
            .IsEmpty();
    }

    // A nullable parameter that 'where' shows writes no row when null, so C# must not compare it before the statement (#472).
    [Test]
    [Arguments(
        "mutation m(t: Int?, p: Pair) { update U u where u.id == 1 && t is not null set { u.tenant_id = t; u.p = p } }"
    )]
    [Arguments(
        "mutation m(t: Int?, p: Pair) { update U u where u.id == 1 && t is not null && u.tenant_id == t set { u.p = p } }"
    )]
    [Arguments(
        "mutation m(t: Int?, p: Pair?) { update U u where u.id == 1 && t is not null && p is not null set { u.tenant_id = t; u.p = p } }"
    )]
    [Arguments(
        "mutation m(r: Double?, t: Time?, o: Odd) { update W w where w.id == 1 && r is not null && t is not null set { w.ratio = r; w.time = t; w.odd = o } }"
    )]
    public async Task A_nullable_parameter_shown_by_where_is_left_to_the_statement(string unit)
    {
        var generated = Generated(unit);

        await LeftToTheStatement(generated);
        await Assert.That(GeneratedCodeCompilation.Errors(Schema + unit, string.Empty)).IsEmpty();
    }

    private static async Task ComparedInCSharp(string generated, string difference)
    {
        await Assert.That(generated).Contains($"if ({difference})");

        await Assert
            .That(generated.IndexOf($"if ({difference})", StringComparison.Ordinal))
            .IsLessThan(generated.IndexOf("SqlStatement(", StringComparison.Ordinal));

        await Assert.That(generated).DoesNotContain("goodb-shared-part");

        await Assert
            .That(generated.Replace("CASE WHEN row_number() OVER", "", StringComparison.Ordinal))
            .DoesNotContain("CASE");
    }

    private static async Task LeftToTheStatement(string generated)
    {
        await Assert.That(generated).Contains("goodb-shared-part");
        await Assert.That(generated).DoesNotContain(Check);
    }

    private static string Generated(string units)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + units))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        if (result.Diagnostics.Length > 0)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return string.Join(
            "\n",
            result
                .GeneratedTrees.Where(x => x.FilePath.Contains("Commands"))
                .Select(x => x.ToString())
        );
    }
}
