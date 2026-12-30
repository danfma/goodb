using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What 'create' writes for '@postgres::column_type' (044).
public class CreateColumnTypeTests
{
    private const string Head = "module m; entity Item { id: Int @primary; ";

    private const string Created1 = "create module m; create entity Item { id: Int @primary; ";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    [Arguments("a: Uuid @postgres::column_type(\"text\");", "a: Uuid;", "alter a: Uuid;")]
    [Arguments(
        "a: Uuid;",
        "a: Uuid @postgres::column_type(\"char(36)\");",
        "alter a: Uuid @postgres::column_type(\"char(36)\");"
    )]
    [Arguments(
        "a: String @postgres::column_type(\"varchar(8)\");",
        "a: String @postgres::column_type(\"varchar(20)\");",
        "alter a: String @postgres::column_type(\"varchar(20)\");"
    )]
    [Arguments("a: String @postgres::column_type(\"inet\");", "a: String;", "alter a: String;")]
    [Arguments(
        "a: Int @postgres::column_type(\"smallint\", force: true);",
        "a: Int;",
        "alter a: Int;"
    )]
    [Arguments(
        "a: Char;",
        "a: Char @postgres::column_type(\"varchar\");",
        "alter a: Char @postgres::column_type(\"varchar\");"
    )]
    [Arguments(
        "a: String @postgres::column_type(\"bpchar(8)\");",
        "a: String @postgres::column_type(\"varchar(10)\");",
        "alter a: String @postgres::column_type(\"varchar(10)\");"
    )]
    [Arguments(
        "a: String @postgres::column_type(\"char\");",
        "a: String @postgres::column_type(\"varchar(10)\");",
        "alter a: String @postgres::column_type(\"varchar(10)\");"
    )]
    [Arguments(
        "a: String(8) @postgres::column_type(\"bpchar(8)\");",
        "a: String(10);",
        "alter a: String(10);"
    )]
    [Arguments(
        "a: String(1) @postgres::column_type(\"char\");",
        "a: String(10);",
        "alter a: String(10);"
    )]
    public async Task A_change_that_loses_nothing_is_altered(string from, string to, string written)
    {
        await Assert
            .That(Created(From(from), Head + to + " }"))
            .IsEqualTo($"module m\n\nalter entity Item {{\n  {written.TrimEnd(';')}\n}}\n");
    }

    [Test]
    [Arguments("a: String;", "a: String @postgres::column_type(\"public.citext\");")]
    [Arguments("a: String;", "a: String @postgres::column_type(\"varchar(8)\");")]
    [Arguments("a: String @postgres::column_type(\"bpchar(8)\");", "a: String(10);")]
    [Arguments(
        "a: String @postgres::column_type(\"bpchar(10)\");",
        "a: String @postgres::column_type(\"varchar(8)\");"
    )]
    [Arguments(
        "a: String @postgres::column_type(\"varchar(20)\");",
        "a: String @postgres::column_type(\"varchar(8)\");"
    )]
    [Arguments("a: Int @postgres::column_type(\"numeric\");", "a: Int;")]
    [Arguments("a: Int @postgres::column_type(\"bigint\");", "a: Int;")]
    [Arguments("a: Uuid;", "a: Uuid @postgres::column_type(\"varchar(8)\", force: true);")]
    [Arguments("a: Decimal @postgres::column_type(\"text\", force: true);", "a: Decimal;")]
    [Arguments("a: Decimal;", "a: Decimal @postgres::column_type(\"text\", force: true);")]
    [Arguments(
        "a: Decimal(18, 2);",
        "a: Decimal(18, 2) @postgres::column_type(\"text\", force: true);"
    )]
    [Arguments("a: Int;", "a: Int @postgres::column_type(\"varchar\", force: true);")]
    [Arguments(
        "a: Int @postgres::column_type(\"varchar(4)\", force: true);",
        "a: Int @postgres::column_type(\"varchar(8)\", force: true);"
    )]
    [Arguments(
        "a: Char @postgres::column_type(\"integer\", force: true);",
        "a: Char @postgres::column_type(\"text\");"
    )]
    public async Task A_change_that_may_refuse_or_lose_values_is_declared(string from, string to)
    {
        var written = Created(From(from), Head + to + " }");

        await Assert.That(written).Contains("declare {");
        await Assert.That(written).Contains("todo");
    }

    [Test]
    public async Task The_type_of_a_scalar_is_written_on_the_member()
    {
        var written = Created(
            [],
            "module m; scalar Address extending String @postgres::column_type(\"inet\"); "
                + "entity Item { id: Int @primary; a: Address }"
        );

        await Assert.That(written).Contains("a: String @postgres::column_type(\"inet\")");
    }

    [Test]
    public async Task A_kept_reference_comes_back_to_a_key_of_a_shorter_column_by_declare()
    {
        const string Key = "id: String @primary @postgres::column_type(\"varchar(20)\"); ";

        var written = Created(
            [
                "create module m; create entity Owner { "
                    + Key
                    + "}; "
                    + "create entity Item { id: Int @primary; owner: Owner?; }",
                "module m; alter entity Item { keep owner }",
                "module m; declare { alter entity Owner { alter id: String @primary "
                    + "@postgres::column_type(\"varchar(8)\") } } run {}",
            ],
            "module m; entity Owner { id: String @primary @postgres::column_type(\"varchar(8)\") } "
                + "entity Item { id: Int @primary; owner: Owner? }"
        );

        await Assert.That(written).Contains("declare {");
    }
}
