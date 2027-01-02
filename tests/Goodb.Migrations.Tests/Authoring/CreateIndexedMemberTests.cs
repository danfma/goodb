using System;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of an index over a computed member (106).</summary>
public sealed class CreateIndexedMemberTests
{
    private static readonly string[] PartReferences =
    [
        "enrollment: Enrollment?;",
        "enrollment: Enrollment? by (tenant shared, id);",
        "enrollment: Enrollment? by (tenant, id shared);",
        "enrollment: Enrollment? by (tenant shared, id shared);",
    ];

    private const string Net = "net: Decimal { this.total - (this.discount ?? 0) }";

    private static readonly string[] Bodies =
    [
        Net,
        "net: Decimal { this.total - 1 }",
        "net: Decimal { this.total * (this.discount ?? 1) + 2.50 }",
        "net: Int { this.day.month * 2 - this.id }",
        "net: Bool { this.discount is null || this.id > 10 }",
        "net: String { this.id > 10 ? \"it's \\\"big\\\"\" : this.code }",
        "net: String { lower(trim(this.code)) + \"-\" }",
        "net: String { fold(this.code) }",
        "net: Bool { this.code like \"a%\" && !(this.id in [1, 2]) }",
        "net: Int { -this.id }",
        "net: Int { this.customer.id * 10 }",
        "net: Decimal? { this.discount }",
        "net: Bool { this.on_sale }",
        "net: Date { this.day }",
        "net: String { this.code ?? \"\" }",
    ];

    [Test]
    public async Task The_migration_has_the_expression_and_the_name()
    {
        var text = Created([], Schema(Net, "index(net);"));

        await Assert
            .That(text)
            .Contains("index((total - (discount ?? 0)), name: \"sale_net_idx\")");

        await Assert
            .That(Created([], Schema(Net, "unique(net, code);")))
            .Contains("unique((total - (discount ?? 0)), code, name: \"sale_net_code_key\")");
    }

    // 123: 'slot.session.year' is a path of the row, and no value of the session of a module 'slot'.
    [Test]
    [Arguments(
        "rules { index(net) }",
        "net: Int { this.slot.session.year }",
        "index((slot.session.year)"
    )]
    [Arguments(
        "",
        "net: Int @stored { this.slot.session.year }",
        "net: Int @stored(slot.session.year)"
    )]
    public async Task The_expression_reads_a_part_named_session(
        string rules,
        string computed,
        string written
    )
    {
        var text = Created(
            [],
            "module shop; entity Slot { session: Date; number: Int; rules { primary(session, number) } }\n"
                + $"entity Visit {{ id: Int @primary; slot: Slot; {rules} }}\nextension Visit {{ {computed} }}"
        );

        await Assert.That(text).Contains(written);
    }

    [Test]
    public async Task Each_body_replays_and_each_change_leaves_nothing_for_a_second_create()
    {
        foreach (var before in Bodies)
        {
            var first = Created([], Schema(before, "index(net desc, id);"));

            await Assert
                .That(Created([first], Schema(before, "index(net desc, id);")))
                .IsEqualTo(string.Empty)
                .Because($"{before}: {first}");

            foreach (var after in Bodies.Where(x => x != before))
            {
                var schema = Schema(after, "index(net desc, id);");
                var second = Created([first], schema);

                await Assert.That(second).Contains("remove index(name: \"sale_net_id_idx\")");
                await Assert.That(second).Contains("add index((");

                await Assert
                    .That(Created([first, second], schema))
                    .IsEqualTo(string.Empty)
                    .Because(
                        $"'{before}' became '{after}': {second} {Created([first, second], schema)}"
                    );
            }
        }
    }

    // The body of one is read by another, in the same module and in another one, and by the value type below it.
    [Test]
    public async Task A_change_below_removes_and_adds_each_index_that_reads_it()
    {
        const string Shop =
            "module shop; entity Order { id: Int @primary; day: Date @index; rules { index(term); index(next); } } "
            + "extension Order { term: Int { this.day.quarter } next: Int { this.term + 1 } }";

        static string Base(string body) =>
            $"module base; extension Date {{ quarter: Int {{ {body} }} }} "
            + "entity Visit { id: Int @primary; day: Date; rules { unique(term); } } "
            + "extension Visit { term: Int { this.day.quarter } }";

        const string Body = "(this.month + 2) / 3";

        var first = Created([], Base(Body), Shop);
        var second = Created([first], Base("(this.month + 5) / 3"), Shop);

        foreach (var name in new[] { "order_term_idx", "order_next_idx", "visit_term_key" })
        {
            await Assert.That(second).Contains($"remove index(name: \"{name}\")");
            await Assert.That(second).Contains($"name: \"{name}\")\n");
        }

        await Assert.That(second).DoesNotContain("order_day_idx");

        await Assert
            .That(Created([first, second], Base("(this.month + 5) / 3"), Shop))
            .IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("net: Decimal { (this.total - ((this.discount ?? 0))) }")]
    [Arguments("net { this.total - (this.discount ?? 0) }")]
    [Arguments("net { ((this.total)) - ((this.discount ?? (0))) }")]
    [Arguments("net: Decimal { let d = this.discount ?? 0; this.total - d }")]
    [Arguments("net: Decimal { this.total - this.off } off: Decimal { this.discount ?? 0 }")]
    public async Task A_body_that_says_the_same_changes_nothing(string body)
    {
        var first = Created([], Schema(Net, "index(net);"));

        await Assert.That(Created([first], Schema(body, "index(net);"))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Parentheses_that_change_nothing_plan_nothing_and_those_that_do_plan_it()
    {
        var first = Created([], Schema("net { this.id * 2 + this.id > 5 }", "index(net);"));

        await Assert
            .That(Created([first], Schema("net { ((this.id * 2) + this.id) > 5 }", "index(net);")))
            .IsEqualTo(string.Empty);

        await Assert
            .That(Created([first], Schema("net { this.id * (2 + this.id) > 5 }", "index(net);")))
            .Contains("add index((");
    }

    [Test]
    public async Task One_that_is_said_twice_is_written_once()
    {
        var schema = Schema(Net, "index(net); index(net);");
        var first = Created([], schema);

        await Assert.That(first.Split("sale_net_idx").Length).IsEqualTo(2);
        await Assert.That(Created([first], schema)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_member_that_the_expression_reads_is_renamed_with_its_column()
    {
        var first = Created([], Schema(Net, "index(net);"));

        var changed = Schema(Net, "index(net);")
            .Replace(
                "total: Decimal;",
                "total: Decimal @column(\"gross\");",
                StringComparison.Ordinal
            );

        var second = Created([first], changed);

        await Assert
            .That(Created([first, second], changed))
            .IsEqualTo(string.Empty)
            .Because(second);
    }

    [Test]
    public async Task A_member_and_a_column_take_the_place_of_each_other()
    {
        var computed = Schema(Net, "index(net);");

        var stored = Schema("other { 1 }", "")
            .Replace(
                "total: Decimal;",
                "total: Decimal; net: Decimal @index;",
                StringComparison.Ordinal
            );

        foreach (var (from, to) in new[] { (computed, stored), (stored, computed) })
        {
            var first = Created([], from);
            var second = Created([first], to).Replace("todo", "0", StringComparison.Ordinal);

            await Assert.That(Created([first, second], to)).IsEqualTo(string.Empty).Because(second);
        }
    }

    [Test]
    public async Task A_function_that_is_another_one_is_altered()
    {
        var schema = Schema("net: String { fold(this.code) }", "index(net);");
        var first = Created([], schema);
        var changed = schema.Replace("= \"fold\"", "= \"lower\"", StringComparison.Ordinal);
        var second = Created([first], changed);

        await Assert.That(second).Contains("alter function fold");

        await Assert
            .That(Created([first, second], changed))
            .IsEqualTo(string.Empty)
            .Because(second);
    }

    // The reference has one column of its own before and after, which is another part of the key it refers to (096).
    [Test]
    [Arguments("index(tenth);", false)]
    [Arguments("unique(tenth, seat);", true)]
    public async Task A_reference_that_shares_another_part_makes_the_index_again(
        string rule,
        bool mayFail
    )
    {
        string Sheet(string shared, string read) =>
            "module app; entity Enrollment { tenant: Int; id: Int; rules { primary(tenant, id) } } "
            + "entity Sheet { code: Int @primary; tenant: Int; id: Int; seat: Int; "
            + $"enrollment: Enrollment? by ({shared}); rules {{ {rule} }} }} "
            + $"extension Sheet {{ tenth {{ this.enrollment.{read} * 10 }} }}";

        var schema = Sheet("tenant, id shared", "tenant");
        var first = Created([], Sheet("tenant shared, id", "id"));

        var second = Created([first], schema)
            .Replace("todo", "sql { SELECT 1 }", StringComparison.Ordinal);

        await Assert.That(second).Contains("(enrollment.tenant * 10)");

        // It is over other values than the one that the rows satisfy.
        await Assert.That(second.Contains("ORM244", StringComparison.Ordinal)).IsEqualTo(mayFail);
        await Assert.That(Created([first, second], schema)).IsEqualTo(string.Empty).Because(second);
    }

    // Whichever part the body reads, and whichever column has it.
    [Test]
    public async Task Each_change_of_a_part_that_a_body_reads_leaves_nothing_for_a_second_create()
    {
        string[] parts = ["id", "tenant"];

        string[] rules =
        [
            "index(tenth);",
            "index(seat, tenth, name: \"i\");",
            "unique(tenth, seat);",
        ];

        var schemas = PartReferences
            .SelectMany(x => rules.SelectMany(y => parts.Select(z => Sheet(x, y, z))))
            .ToList();

        var problems = schemas
            .SelectMany(before =>
                schemas
                    .Select(after => (after, Problem: Problem(before, after)))
                    .Where(x => x.Problem is not null)
                    .Select(x => $"{before}\n=> {x.after}\n{x.Problem}")
            )
            .ToList();

        await Assert.That(string.Join("\n\n", problems.Take(4))).IsEqualTo(string.Empty);

        static string Sheet(string reference, string rule, string read) =>
            "module app; entity Enrollment { tenant: Int; id: Int; rules { primary(tenant, id) } } "
            + $"entity Sheet {{ code: Int @primary; tenant: Int; id: Int; seat: Int; {reference} rules {{ {rule} }} }} "
            + $"extension Sheet {{ tenth {{ this.enrollment.{read} * 10 }} }}";

        static string? Problem(params string[] versions)
        {
            var rounds = new CreateRounds();

            return versions
                .Select(x => rounds.Create(Project(x)))
                .FirstOrDefault(x => x is not null);
        }
    }

    private static string Schema(string members, string rules) =>
        "module app; function fold(value: String): String = \"fold\"; "
        + "entity Customer { id: Int @primary } "
        + "entity Sale { id: Int @primary; total: Decimal; discount: Decimal?; day: Date; code: String; "
        + $"on_sale: Bool; customer: Customer{(rules.Length == 0 ? "" : $"; rules {{ {rules} }}")} }} "
        + $"extension Sale {{ {members} }}";
}
