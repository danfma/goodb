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
        "unique(shop, code, distinct_nulls: false);",
        "\"t_shop_code_key\" ON \"app\".\"t\" (\"shop\", \"code\") NULLS NOT DISTINCT",
        "(\"shop\", ifnull(\"code\", ''), \"code\" IS NULL)"
    )]
    [Arguments(
        "unique(code, shop, distinct_nulls: false, where: shop > 0, name: \"one\");",
        "\"one\" ON \"app\".\"t\" (\"code\", \"shop\") NULLS NOT DISTINCT WHERE",
        "(ifnull(\"code\", ''), \"code\" IS NULL, \"shop\") WHERE"
    )]
    [Arguments(
        "unique(amount, distinct_nulls: false);",
        "(\"amount\") NULLS NOT DISTINCT",
        "(ifnull(\"amount\", '0') COLLATE goodb_decimal, \"amount\" IS NULL)"
    )]
    [Arguments(
        "unique(hall, room, distinct_nulls: false);",
        "(\"hall_id\", \"room_id\") NULLS NOT DISTINCT",
        "(\"hall_id\", ifnull(\"room_id\", ''), \"room_id\" IS NULL)"
    )]
    [Arguments(
        "unique(shop, fold(code), distinct_nulls: false);",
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
    [Arguments("unique(shop, name, distinct_nulls: false);", "ORM510")]
    [Arguments("unique(shop, hall, distinct_nulls: false);", "ORM510")]
    [Arguments("unique(shop, code, distinct_nulls: same);", "ORM109")]
    [Arguments("unique(shop, code, distinct_nulls: \"false\");", "ORM109")]
    [Arguments("unique(shop, code, distinct_nulls: false, distinct_nulls: false);", "ORM109")]
    [Arguments("unique(shop, code, distinct_nulls: true, distinct_nulls: false);", "ORM109")]
    [Arguments("index(shop, code, distinct_nulls: false);", "ORM109")]
    [Arguments("index(shop, code, distinct_nulls: true);", "ORM109")]
    [Arguments("postgres::index(shop, code, distinct_nulls: false);", "ORM109")]
    [Arguments("unique(shop, code); unique(shop, code, distinct_nulls: false);", "ORM032")]
    public async Task What_it_cannot_say_is_refused(string rule, string expected)
    {
        await Assert
            .That(string.Join("|", Reported(rule).Select(x => x[..6]).Distinct()))
            .IsEqualTo(expected);
    }

    [Test]
    [Arguments("unique(shop, code{0});")]
    [Arguments("unique(shop, name{0});")]
    [Arguments("unique(shop, code{0}, where: shop > 0);")]
    [Arguments("unique(shop, fold(code){0});")]
    public async Task Distinct_nulls_are_what_it_has_without_the_argument(string rule)
    {
        var said = rule.Replace("{0}", ", distinct_nulls: true");
        var silent = rule.Replace("{0}", "");

        await Assert.That(Reported(said)).IsEmpty();

        await Assert
            .That(Filled.Generated(Schema(said), "").Replace(", distinct_nulls: true", ""))
            .IsEqualTo(Filled.Generated(Schema(silent), ""));
    }

    [Test]
    public async Task A_reference_names_one_that_says_that_its_nulls_are_distinct()
    {
        var reference = Filled.Diagnostics(
            Schema("unique(shop, name, distinct_nulls: true);")
                + "\nentity U { id: Int @primary; t: T by (shop, name) }"
        );

        await Assert.That(reference).IsEmpty();
    }

    [Test]
    [Arguments(
        "unique(shop, code, nulls: same);",
        "'nulls: same' was removed; write 'distinct_nulls: false'"
    )]
    [Arguments(
        "unique(code, nulls: same, where: shop > 0);",
        "'nulls: same' was removed; write 'distinct_nulls: false'"
    )]
    [Arguments(
        "unique(code, nulls: same);",
        "'nulls: same' was removed; write 'distinct_nulls: false'"
    )]
    [Arguments(
        "unique(shop, code, nulls: distinct);",
        "'nulls:' was removed; write 'distinct_nulls: false' where two nulls are one value, or 'distinct_nulls: true' where they are two"
    )]
    public async Task The_form_of_before_tells_what_to_write(string rule, string message)
    {
        var reported = Reported(rule);

        await Assert.That(reported).Count().IsEqualTo(1);
        await Assert.That(reported[0]).StartsWith("ORM105");
        await Assert.That(reported[0]).Contains(message);
    }

    [Test]
    [Arguments("distinct_nulls: false")]
    [Arguments("distinct_nulls: true")]
    public async Task One_optional_member_alone_stays_in_rules_and_not_on_the_member(
        string argument
    )
    {
        await Assert.That(Reported($"unique(code, {argument});")).IsEmpty();

        var onMember = Filled.Diagnostics(
            $"module app\nentity T {{ id: Int @primary; code: String? @unique({argument}) }}"
        );

        await Assert.That(string.Join("\n", onMember)).Contains($"unique(code, {argument})");
    }

    [Test]
    public async Task No_reference_names_it()
    {
        var reference = Filled.Diagnostics(
            Schema("unique(shop, code, distinct_nulls: false);")
                + "\nentity U { id: Int @primary; t: T by (shop, code) }"
        );

        await Assert
            .That(string.Join("\n", reference))
            .Contains("whose member 'code' cannot be part of a referenced key");
    }

    private static string[] Reported(string rule) => Filled.Diagnostics(Schema(rule));

    private static string Schema(string rule) =>
        "module app\nfunction fold(value: String?): String? = \"fold\"\nentity Room { id: Int @primary }\n"
        + $"entity T {{ {Members} rules {{ {rule} }} }}";
}
