using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>Feature 116: a column of a migration that the database computes and keeps.</summary>
public sealed class KeptColumnReplayTests
{
    private const string Created = """
        create module app
        create function fold(value: String): String = "fold"
        create entity Payment { id: Int @primary; created_at: DateTime; paid_at: DateTime?; total: Decimal(12, 2); code: String }
        """;

    private const string Kept =
        "module app; alter entity Payment { add moment: DateTime @stored(paid_at ?? created_at) }";

    private const string Column =
        "\"moment\" timestamptz GENERATED ALWAYS AS (COALESCE(\"paid_at\", \"created_at\")) STORED NOT NULL";

    [Test]
    public async Task The_column_is_generated() =>
        await Assert.That(Sql(Created, Kept)).Contains(Column);

    [Test]
    public async Task What_an_entity_is_created_with_is_too() =>
        await Assert
            .That(
                Sql(
                    "create module app; create entity Payment { id: Int @primary; at: DateTime; due: DateTime @stored(at) @column(\"due_at\") @unique; rules { index(due, id) } }"
                )
            )
            .Contains("\"due_at\" timestamptz GENERATED ALWAYS AS (\"at\") STORED NOT NULL");

    [Test]
    public async Task A_renamed_member_is_renamed_in_the_expression() =>
        await Assert
            .That(
                Sql(Created, Kept, "module app; alter entity Payment { rename paid_at to settled }")
            )
            .Contains("COALESCE(\"settled\", \"created_at\")");

    [Test]
    public async Task A_renamed_column_keeps_its_expression() =>
        await Assert
            .That(
                Sql(Created, Kept, "module app; alter entity Payment { rename moment to instant }")
            )
            .Contains(Column.Replace("moment", "instant"));

    [Test]
    public async Task Another_expression_and_another_type_are_an_alteration() =>
        await Assert
            .That(
                Sql(
                    Created,
                    Kept,
                    "module app; alter entity Payment { alter moment: String @stored(fold(code)) }"
                )
            )
            .Contains(
                "\"moment\" text GENERATED ALWAYS AS (\"fold\"(CAST(\"code\" AS text))) STORED NOT NULL"
            );

    [Test]
    public async Task It_goes_and_what_it_read_goes_after_it() =>
        await Assert
            .That(
                Sql(Created, Kept, "module app; alter entity Payment { drop moment; drop paid_at }")
            )
            .DoesNotContain("GENERATED");

    [Test]
    public async Task A_renamed_module_is_renamed_in_the_expression()
    {
        var renamed = new[]
        {
            Created,
            "create module shop; create entity Item { id: Int @primary; code: String; folded: String @stored(app.fold(code)) }",
            "rename module app to base",
        };

        await Assert.That(Sql(renamed)).Contains("\"fold\"(");

        await Assert
            .That(Replayed.Said([.. renamed, "module base; drop function fold"]))
            .Contains("shop.Item");
    }

    [Test]
    [Arguments("add x: DateTime @stored(now())", "ORM710", "it reads 'now()'")]
    [Arguments("add x: DateTime @stored(paid_at)", "ORM710", "the member is a 'DateTime?'")]
    [Arguments("add x: Int @stored(total + 1)", "ORM710", "it computes a Decimal")]
    [Arguments("add x: Decimal(9, 2) @stored(total + 1)", "ORM710", "no size")]
    [Arguments("add x: Int @concurrency @stored(id + 1)", "ORM710", "no size")]
    [Arguments("add x: DateTime @stored(missing)", "ORM710", "'missing'")]
    [Arguments("add x: DateTime @stored(paid_at ?? created_at) = now()", "ORM230", "no '= …'")]
    [Arguments("add x: DateTime @stored", "ORM", "@stored(paid_at ?? created_at)")]
    [Arguments(
        "add x: DateTime @stored(created_at) @default(now())",
        "ORM710",
        "takes '@column(\"…\")'"
    )]
    [Arguments(
        "add x: DateTime @stored(moment)",
        "ORM710",
        "it reads 'moment', which the database"
    )]
    [Arguments("add check(moment > created_at)", "ORM710", "names a member that is computed")]
    [Arguments("alter moment: DateTime", "ORM236", "write 'drop moment' and then 'add'")]
    [Arguments(
        "alter created_at: DateTime @stored(paid_at ?? created_at)",
        "ORM236",
        "write 'drop created_at', which loses it"
    )]
    [Arguments("keep moment", "ORM236", "write 'drop moment'")]
    [Arguments("keep paid_at", "ORM236", "Payment.moment is computed from 'paid_at'")]
    [Arguments("drop paid_at", "ORM236", "Payment.moment is computed from 'paid_at'")]
    [Arguments("alter created_at: DateTime?", "ORM710", "the member is a 'DateTime?'")]
    [Arguments("adopt x: DateTime", "ORM230", "name: Type @stored(…)")]
    public async Task What_no_column_keeps_is_refused_once(
        string change,
        string code,
        string expected
    )
    {
        var said = Replayed.Said(Created, Kept, $"module app; alter entity Payment {{ {change} }}");

        await Assert.That(said).StartsWith(code);
        await Assert.That(said).Contains(expected);
        await Assert.That(said.Split('\n').Length).IsEqualTo(1).Because(said);
    }

    [Test]
    public async Task What_a_statement_leaves_without_its_value_is_refused_there() =>
        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Kept,
                    "module app\nalter entity Payment { alter created_at: DateTime? }\nalter entity Payment { drop moment }"
                )
            )
            .StartsWith("ORM710 0003(2,");

    [Test]
    public async Task An_external_entity_has_none() =>
        await Assert
            .That(
                Replayed.Said(
                    "create module app; external entity Payment { id: Int @primary; twice: Int @stored(id + id) }"
                )
            )
            .Contains("something else makes the table");

    [Test]
    public async Task A_data_statement_reads_it_and_does_not_write_it()
    {
        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Kept,
                    "module app\ninsert Payment p { p.id = 1; p.created_at = now(); p.total = 1; p.code = \"a\" }\nupdate Payment p where p.moment == p.created_at set { p.code = \"b\" }"
                )
            )
            .IsEmpty();

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Kept,
                    "module app\nupdate Payment p where p.id == 1 set { p.moment = p.created_at }"
                )
            )
            .StartsWith("ORM239 0003");
    }

    // 086: what names the member goes on naming its column.
    [Test]
    [Arguments("shop: Shop", "shop.id", "shop: Int @column(\"shop_id\")", "shop")]
    [Arguments(
        "shop: Shop by (tenant_id shared, code)",
        "shop.code",
        "shop: Int @column(\"shop_code\")",
        "shop"
    )]
    public async Task What_reads_a_relation_that_becomes_a_value_or_the_reverse_follows_it(
        string relation,
        string part,
        string value,
        string name
    )
    {
        static string Of(string member, string read) =>
            "create module app; create entity Shop { id: Int @primary; tenant_id: Int; code: Int; rules { unique(tenant_id, code) } }; "
            + $"create entity Payment {{ id: Int @primary; tenant_id: Int; {member}; twice: Int @stored({read} * 2 + tenant_id); "
            + $"rules {{ index(twice, id) }} }}";

        static string Altered(string member) =>
            $"module app; alter entity Payment {{ alter {member} }}";

        var ofRelation = Of(relation, part);
        var ofValue = Of(value, name);

        await Assert.That(Sql(ofRelation)).Contains($"(\"shop_{part[5..]}\" * 2)");
        await Assert.That(Parts(ofRelation, Altered(value))).IsEqualTo(Parts(ofValue));
        await Assert.That(Parts(ofValue, Altered(relation))).IsEqualTo(Parts(ofRelation));

        // The column is computed from the member by the name that it has now.
        await Assert
            .That(
                Replayed.Said(
                    ofRelation,
                    Altered(value),
                    "module app; alter entity Payment { drop shop }"
                )
            )
            .Contains("Payment.twice is computed from 'shop'");
    }

    private static string Sql(params string[] files) => Replayed.Sql(Replayed.State(files));

    // A member that is converted goes after the others.
    private static string Parts(params string[] files) =>
        string.Join('\n', Sql(files).Split(", ").Select(x => x.TrimEnd(')', ';')).Order());
}
