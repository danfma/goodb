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
        "module app;\n"
        + "@primary(tenant_id, id) entity Pair { tenant_id: Int; id: Int; }\n"
        + "@primary(at, id) entity Slot { at: DateTime; id: Int; }\n"
        + "@primary(local, ratio, time, id) entity Odd { local: LocalDateTime; ratio: Double; time: Time; id: Int; }\n"
        + "entity U { id: Int @primary; tenant_id: Int; p: Pair(tenant_id: tenant_id); "
        + "q: Pair(tenant_id: tenant_id)?; }\n"
        + "entity V { id: Int @primary; at: DateTime; slot: Slot(at: at); }\n"
        + "entity W { id: Int @primary; local: LocalDateTime; ratio: Double; time: Time; "
        + "odd: Odd(local: local, ratio: ratio, time: time); }\n";

    private const string Check =
        "throw new global::Goodb.Abstractions.Sessions.SharedPartMismatchException(";

    private const string Marker = "goodb-shared-part|app.U|p|tenant_id|";

    [Test]
    public async Task Two_values_of_the_caller_are_compared_before_the_statement()
    {
        var generated = Generated(
            "mutation m(t: Int, p: Pair) { insert U u { u.id = 1, u.tenant_id = t, u.p = p } }"
        );

        await Assert.That(generated).Contains("if (p.TenantId != t)");
        await Assert.That(generated).Contains(Check + "\"app.U\", \"p\", \"tenant_id\");");
        await Assert
            .That(generated.IndexOf(Check, StringComparison.Ordinal))
            .IsLessThan(generated.IndexOf("PreparedStatement(", StringComparison.Ordinal));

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

    [Test]
    public async Task A_key_of_a_binding_is_compared_after_it_and_what_the_caller_gives_before_it()
    {
        var generated = Generated(
            "mutation m(t: Int, p: Pair) { "
                + "with made = (insert Pair x { x.tenant_id = t, x.id = 1 }) "
                + "with first = (insert U u { u.id = 1, u.tenant_id = t, u.p = p }) "
                + "insert U u { u.id = 2, u.tenant_id = t, u.p = made } }"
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

    [Test]
    public async Task A_date_and_a_number_are_compared_as_the_database_holds_them()
    {
        var generated = Generated(
            "mutation a(at: DateTime, s: Slot) { insert V v { v.id = 1, v.at = at, v.slot = s } }\n"
                + "mutation b(l: LocalDateTime, r: Double, t: Time, o: Odd) "
                + "{ insert W w { w.id = 1, w.local = l, w.ratio = r, w.time = t, w.odd = o } }"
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
        "mutation m(at: DateTime, s: Slot) { insert V v { v.id = 1, v.at = at, v.slot = s } }"
    )]
    [Arguments(
        "mutation m(l: LocalDateTime, r: Double, t: Time, o: Odd) "
            + "{ insert W w { w.id = 1, w.local = l, w.ratio = r, w.time = t, w.odd = o } }"
    )]
    [Arguments(
        "mutation m(p: Pair) { update U u where u.id == 1 set { u.tenant_id = 2, u.p = p } }"
    )]
    [Arguments("mutation m(p: Pair) { update U u where u.id == 1 set { u.p = p } returning u }")]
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
        "mutation m() { with made = (insert Desk d { d.a = 1, d.b = 1, d.tenant_id = 1 }) "
            + "insert B b { b.id = 1, b.tenant_id = 1, b.desk = made } }"
    )]
    public async Task A_shared_part_that_the_key_does_not_carry_is_not_compared(string unit)
    {
        var generated = Generated(
            "@primary(a, b) @unique(tenant_id, a, b) entity Desk { a: Int; b: Int; tenant_id: Int; }\n"
                + "entity B { id: Int @primary; tenant_id: Int; desk: Desk(tenant_id: tenant_id)?; spare: Desk?; }\n"
                + unit
        );

        await Assert.That(generated).DoesNotContain("goodb-shared-part");
        await Assert.That(generated).DoesNotContain(Check);
    }

    [Test]
    public async Task A_shared_member_that_an_insert_positions_is_compared_with_the_position()
    {
        var generated = Generated(
            "entity Line { id: Int @primary; box: Box; tenant_id: Int; p: Pair(tenant_id: tenant_id); }\n"
                + "entity Box { id: Int @primary; lines: List<Line>(index: tenant_id); }\n"
                + "mutation m(p: Pair) { insert Line l { l.id = 1, l.box = 1, l.p = p } }"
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
                        + "entity D { id: Int @primary; tenant_id: Int @default(\"x\"); p: Pair(tenant_id: tenant_id); }\n"
                        + "mutation m(p: Pair) { insert D d { d.id = 1, d.p = p } }"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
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
