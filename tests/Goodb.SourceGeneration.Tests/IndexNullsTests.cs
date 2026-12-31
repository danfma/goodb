using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 101: a <c>unique</c> whose nulls are the same.</summary>
public sealed class IndexNullsTests
{
    private const string Members =
        "id: Int @primary; shop: Int; code: String?; name: String; amount: Decimal?; room: Room?; hall: Room;";

    [Test]
    [Arguments(
        "unique(shop, code, nulls: same);",
        "\"t_shop_code_key\" ON \"app\".\"t\" (\"shop\", \"code\") NULLS NOT DISTINCT",
        "(\"shop\", ifnull(\"code\", ''), \"code\" IS NULL)"
    )]
    [Arguments(
        "unique(code, shop, nulls: same, where: shop > 0, name: \"one\");",
        "\"one\" ON \"app\".\"t\" (\"code\", \"shop\") NULLS NOT DISTINCT WHERE",
        "(ifnull(\"code\", ''), \"code\" IS NULL, \"shop\") WHERE"
    )]
    [Arguments(
        "unique(amount, nulls: same);",
        "(\"amount\") NULLS NOT DISTINCT",
        "(ifnull(\"amount\", '0') COLLATE goodb_decimal, \"amount\" IS NULL)"
    )]
    [Arguments(
        "unique(hall, room, nulls: same);",
        "(\"hall_id\", \"room_id\") NULLS NOT DISTINCT",
        "(\"hall_id\", ifnull(\"room_id\", ''), \"room_id\" IS NULL)"
    )]
    [Arguments(
        "unique(shop, fold(code), nulls: same);",
        "(\"shop\", \"fold\"(CAST(\"code\" AS text))) NULLS NOT DISTINCT",
        "(\"shop\", ifnull(\"fold\"(\"code\"), ''), \"fold\"(\"code\") IS NULL)"
    )]
    public async Task Each_database_has_it_in_its_own_way(
        string rule,
        string postgreSql,
        string sqlite
    )
    {
        await Assert.That(Reported(rule)).IsEmpty();

        var generated = Filled
            .Generated(Schema(rule), "")
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");

        await Assert.That(generated).Contains(postgreSql);
        await Assert.That(generated).Contains(sqlite);
    }

    [Test]
    [Arguments("unique(shop, name, nulls: same);", "ORM510")]
    [Arguments("unique(shop, hall, nulls: same);", "ORM510")]
    [Arguments("unique(shop, code, nulls: distinct);", "ORM109")]
    [Arguments("unique(shop, code, nulls: \"same\");", "ORM109")]
    [Arguments("unique(shop, code, nulls: same, nulls: same);", "ORM109")]
    [Arguments("index(shop, code, nulls: same);", "ORM109")]
    [Arguments("postgres::index(shop, code, nulls: same);", "ORM109")]
    [Arguments("unique(shop, code); unique(shop, code, nulls: same);", "ORM032")]
    public async Task What_it_cannot_say_is_refused(string rule, string expected)
    {
        await Assert
            .That(string.Join("|", Reported(rule).Select(x => x[..6]).Distinct()))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task One_optional_member_alone_stays_in_rules_and_not_on_the_member()
    {
        await Assert.That(Reported("unique(code, nulls: same);")).IsEmpty();

        var onMember = Filled.Diagnostics(
            "module app\nentity T { id: Int @primary; code: String? @unique(nulls: same) }"
        );

        await Assert.That(string.Join("\n", onMember)).Contains("unique(code, nulls: same)");
    }

    [Test]
    public async Task No_reference_and_no_conflict_names_it()
    {
        var reference = Filled.Diagnostics(
            Schema("unique(shop, code, nulls: same);")
                + "\nentity U { id: Int @primary; t: T by (shop, code) }"
        );

        await Assert
            .That(string.Join("\n", reference))
            .Contains("whose member 'code' cannot be part of a referenced key");

        var conflict = Filled.Diagnostics(
            Schema("unique(shop, code, nulls: same);"),
            "mutation add(h: Room) { insert T t matched by t.shop, t.code { t.id = 1; t.shop = 1; t.name = \"n\"; t.hall = h } else discard }"
        );

        await Assert.That(string.Join("\n", conflict)).Contains("is not a key of 'T'");
    }

    private static string[] Reported(string rule) => Filled.Diagnostics(Schema(rule));

    private static string Schema(string rule) =>
        "module app\nfunction fold(value: String?): String? = \"fold\"\nentity Room { id: Int @primary }\n"
        + $"entity T {{ {Members} rules {{ {rule} }} }}";
}
