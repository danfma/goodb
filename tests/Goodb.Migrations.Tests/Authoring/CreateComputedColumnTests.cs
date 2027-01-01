using System;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a computed member that the database keeps (116).</summary>
public sealed class CreateComputedColumnTests
{
    private const string Members = "low: Int; high: Int?";

    private const string Kept = "top @stored { this.high ?? this.low }";

    private const string Computed = "top { this.high ?? this.low }";

    private const string TableIsWrittenAgain =
        "// The database computes it for each row: the table is written again, and is locked meanwhile.";

    [Test]
    public async Task A_table_is_created_with_the_column()
    {
        var text = Created([], Schema(Members, Kept, "index(top); index(code, top)"));

        await Assert.That(text).Contains("top: Int @stored(high ?? low) @index");
        await Assert.That(text).Contains("index(code, top)");
    }

    // The text that 'create' writes is read as the schema is, parentheses and conversions included.
    [Test]
    [Arguments("cost @stored { this.price * this.low }")]
    [Arguments("cost @stored { (this.price - 1) * (this.low + 1) }")]
    [Arguments("size: String @stored { (this.high ?? this.low) > 5 ? \"big\" : \"small\" }")]
    public async Task What_it_wrote_is_no_change(string member)
    {
        var schema = Schema(Members + "; price: Decimal", member, "index(code, low)");

        await Assert.That(Created([Created([], schema)], schema)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task It_is_added_and_dropped_with_the_index_over_it()
    {
        var without = Schema(Members, Computed, "index(code, top)");
        var with = Schema(Members, Kept, "index(code, top)");
        var first = Created([], without);
        var putOn = Created([first], with);

        await Assert.That(putOn).Contains("remove index(name: \"payment_code_top_idx\")");

        await Assert
            .That(Lines(putOn))
            .Contains($"{TableIsWrittenAgain}\nadd top: Int @stored(high ?? low)");

        await Assert.That(putOn).Contains("add index(code, top)");

        var takenOff = Created([first, putOn], without);

        await Assert.That(takenOff).Contains("drop top");
        await Assert.That(takenOff).DoesNotContain("keep");
        await Assert.That(takenOff).DoesNotContain("remove index");
        await Assert.That(takenOff).Contains("add index(code, (high ?? low)");
        await Assert.That(Created([first, putOn, takenOff], without)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Another_body_is_an_alteration_that_says_what_it_does_to_the_table()
    {
        var first = Created([], Schema(Members, Kept, "index(top)"));

        var second = Created(
            [first],
            Schema(Members, "top @stored { this.low + 1 }", "index(top)")
        );

        await Assert
            .That(Lines(second))
            .Contains($"{TableIsWrittenAgain}\nalter top: Int @stored(low + 1)");

        await Assert.That(second).DoesNotContain("index");
        await Assert.That(second).DoesNotContain("todo");
    }

    [Test]
    public async Task The_same_body_in_other_words_changes_nothing()
    {
        var first = Created([], Schema(Members, Kept, ""));

        var other = Schema(
            Members,
            "other { this.high ?? this.low } top @stored { (this.other) }",
            ""
        );

        await Assert.That(Created([first], other)).IsEqualTo(string.Empty);
    }

    // The values that somebody wrote are for a person to let go of, be their column live or kept aside.
    [Test]
    public async Task A_member_with_values_becomes_one_only_as_a_person_writes_it()
    {
        var first = Created([], Schema($"{Members}; top: Int @index", "", ""));
        var schema = Schema(Members, Kept, "index(top)");
        var second = Created([first], schema);

        await Assert
            .That(second)
            .Contains("`alter entity Payment { drop top; add top: Int @stored(high ?? low) }`");

        await Assert.That(second).Contains("todo");
        await Assert.That(second).DoesNotContain("keep top");

        var written =
            "module app; alter entity Payment { drop top; add top: Int @stored(high ?? low) }";

        var third = Created([first, written], schema);

        await Assert.That(third).Contains("add index(top)");
        await Assert.That(Created([first, written, third], schema)).IsEqualTo(string.Empty);

        var without = Created([first], Schema(Members, "", ""));

        await Assert.That(without).Contains("keep top");
        await Assert.That(Created([first, without], schema)).Contains("drop top; add top: Int");
    }

    [Test]
    public async Task One_that_gets_values_of_its_own_is_dropped_and_added()
    {
        var first = Created([], Schema(Members, Kept, "index(top)"));
        var second = Lines(Created([first], Schema($"{Members}; top: Int @index", "", "")));

        await Assert.That(second).Contains("drop top\n");
        await Assert.That(second).Contains("add top: Int = todo");
        await Assert.That(second).Contains("add index(top)");
        await Assert.That(second).DoesNotContain("the old");
    }

    // The table is written once the rows have what the column is computed from.
    [Test]
    public async Task One_over_a_member_that_is_filled_waits_for_that()
    {
        var first = Created([], Schema(Members, "top @stored { this.low }", "index(top)"));

        var second = Lines(
            Created(
                [first],
                Schema(
                    $"{Members}; next: Int @unique",
                    "top @stored { this.next }",
                    "index(top); unique(top, low)"
                )
            )
        );

        await Assert.That(second).Contains("drop top");
        await InOrder(second, "add next: Int?", "todo", "alter next: Int @unique", "add top: Int");
        await InOrder(second, "add top: Int", "add index(top)");
        await InOrder(second, "add top: Int", "add unique(top, low)");
    }

    // PostgreSQL changes no type of a column that another one is computed from, and the person's SQL does it in 'declare'.
    [Test]
    public async Task One_over_a_member_that_declare_changes_goes_before_and_comes_back()
    {
        var first = Created([], Schema(Members, "top @stored { this.code }", "index(top)"));

        var second = Lines(
            Created(
                [first],
                Schema(Members, "top @stored { this.code }", "index(top)", code: "Int")
            )
        );

        await InOrder(second, "drop top", "declare", "alter code: Int", "run", "add top: Int");
        await InOrder(second, "add top: Int", "add index(top)");
    }

    [Test]
    public async Task What_it_read_goes_after_it()
    {
        var first = Created([], Schema($"{Members}; old: Int", "top @stored { this.old }", ""));

        await InOrder(Created([first], Schema(Members, "", "")), "drop top", "keep old");

        await InOrder(
            Created([first], Schema(Members, "top @stored { this.low }", "")),
            "alter top: Int @stored(low)",
            "keep old"
        );
    }

    [Test]
    public async Task A_function_that_it_calls_comes_before_it_and_is_known_to_be_called()
    {
        const string Folded = "top @stored { fold(this.code) }";
        var first = Created([], Schema(Members, "", ""));

        await Assert.That(first).DoesNotContain("fold");

        var second = Created([first], Schema(Members, Folded, ""));

        await InOrder(second, "create function fold", "add top: String @stored(fold(code))");

        var third = Created(
            [first, second],
            Schema(Members, Folded, "")
                .Replace("function fold(value: String): String = \"fold\"; ", "")
                .Replace("fold(this.code)", "this.code")
        );

        await Assert.That(third).Contains("which a computed column still calls");
    }

    [Test]
    public async Task A_table_of_another_owner_is_adopted_without_it_and_then_takes_it()
    {
        static string Of(string head, string members, string extension, string rules = "") =>
            $"module app; {head}entity Payment {{ id: Int @primary; low: Int; {members}{rules} }} {extension}";

        const string Extension = "extension Payment { top @stored { this.low + 1 } }";

        var bare = Created([], Of("external ", "", ""));
        var adopted = Lines(Created([bare], Of("", "", Extension, "rules { index(top) }")));

        await InOrder(
            adopted,
            "adopt entity Payment",
            "alter entity Payment",
            "add top: Int @stored(low + 1)"
        );

        await InOrder(adopted, "add top: Int", "add index(top)");

        var had = Created([], Of("external ", "top: Int; ", ""));
        var kept = Lines(Created([had], Of("", "", Extension, "rules { index(top) }")));

        await InOrder(kept, "adopt entity Payment", "adopt top: Int @stored(low + 1)");
        await InOrder(kept, "adopt top: Int", "add index(top)");
    }

    // 086: the column of the member stays, and so does what the database computes from it.
    [Test]
    [Arguments("shop: Shop", "shop.id", "shop: Int @column(\"shop_id\")")]
    [Arguments(
        "shop: Shop by (tenant_id shared, code)",
        "shop.code",
        "shop: Int @column(\"shop_code\")"
    )]
    public async Task One_over_a_relation_that_becomes_a_value_or_the_reverse_stays(
        string relation,
        string part,
        string value
    )
    {
        static string Of(string member, string read) =>
            "module app; entity Shop { id: Int @primary; tenant_id: Int; code: Int; rules { unique(tenant_id, code) } } "
            + $"entity Payment {{ id: Int @primary; tenant_id: Int; {member}; rules {{ index(twice) }} }} "
            + $"extension Payment {{ twice @stored {{ this.{read} * 2 }} }}";

        var ofRelation = Of(relation, part);
        var ofValue = Of(value, "shop");

        foreach (var (from, to) in new[] { (ofRelation, ofValue), (ofValue, ofRelation) })
        {
            var first = Created([], from);
            var second = Created([first], to);

            await Assert.That(second).Contains("alter shop: ");
            await Assert.That(second).DoesNotContain("twice");
            await Assert.That(Created([first, second], to)).IsEqualTo(string.Empty);
        }
    }

    [Test]
    public async Task Each_state_leads_to_each_other_one_and_leaves_nothing_for_a_second_create()
    {
        var members = new[]
        {
            Members,
            "low: Long; high: Int?",
            "low: Int?; high: Int?",
            "low: Int; high: Int?; next: Int",
            "low: Int; high: Int?; top: Int",
        };

        var bodies = new[]
        {
            "",
            "top { this.high ?? this.id }",
            "top @stored { this.high ?? this.id }",
            "top @stored { this.high }",
            "top @stored { this.low + this.id }",
            "top @stored { fold(this.code) }",
            "top @stored { this.code } second @stored { this.code }",
        };

        var rules = new[]
        {
            "",
            "index(top)",
            "unique(top)",
            "unique(top, id); index(code, top desc)",
        };

        var schemas = members
            .SelectMany(x => bodies.SelectMany(y => rules.Select(z => (x, y, z))))
            .Where(x =>
                x.y.Length > 0 && !x.x.Contains("top") || x.z.Length == 0 && x.y.Length == 0
            )
            // A 'unique' of one member is written on it, and a member of an extension takes none.
            .Where(x => x.z != "unique(top)")
            .Select(x => Schema(x.x, x.y, x.z))
            .ToList();

        var refused = schemas
            .SelectMany(x => Project(x).Diagnostics, (x, problem) => $"{x}: {problem.Message}")
            .ToList();

        await Assert.That(string.Join("\n", refused.Take(8))).IsEqualTo(string.Empty);

        var problems = schemas
            .AsParallel()
            .SelectMany(before =>
                schemas
                    // What a person decides is not written, and a second create says it again.
                    .Where(x => !(before.Contains("top: Int") && x.Contains("top @stored")))
                    .Select(after => (after, Problem: Problem(before, after)))
                    .Where(x => x.Problem is not null)
                    .Select(x => $"{before}\n=> {x.after}\n{x.Problem}")
            )
            .ToList();

        await Assert.That(string.Join("\n\n", problems.Take(4))).IsEqualTo(string.Empty);

        static string? Problem(params string[] versions)
        {
            var rounds = new CreateRounds();

            return versions
                .Select(x => rounds.Create(Project(x)))
                .FirstOrDefault(x => x is not null);
        }
    }

    private static async Task InOrder(string text, params string[] parts)
    {
        var at = 0;

        foreach (var part in parts)
        {
            var found = text.IndexOf(part, at, StringComparison.Ordinal);
            await Assert.That(found).IsGreaterThanOrEqualTo(at).Because($"'{part}' in {text}");
            at = found + part.Length;
        }
    }

    private static string Lines(string text) =>
        string.Join("\n", text.Split('\n').Select(x => x.Trim()));

    private static string Schema(
        string members,
        string extension,
        string rules,
        string code = "String"
    ) =>
        "module app; function fold(value: String): String = \"fold\"; "
        + $"entity Payment {{ id: Int @primary; code: {code}; {members}"
        + $"{(rules.Length == 0 ? "" : $"; rules {{ {rules} }}")} }} "
        + $"{(extension.Length == 0 ? "" : $"extension Payment {{ {extension} }}")}";
}
