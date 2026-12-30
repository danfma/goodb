using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What 'create' writes for the size of a type (079).
public class CreateSizedTypeTests
{
    private const string Head = "module m; entity Item { id: Int @primary; ";

    private const string Created1 = "create module m; create entity Item { id: Int @primary; ";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    [Arguments("a: String(120);")]
    [Arguments("a: Decimal(18, 2);")]
    [Arguments("a: String(8)?;")]
    [Arguments("a: String(8) @postgres::column_type(\"varchar(20)\");")]
    [Arguments("a: Int @postgres::column_type(\"smallint\", force: true);")]
    public async Task The_size_and_the_column_type_are_written(string member)
    {
        var written = Created([], Head + member + " }");

        await Assert.That(written).Contains(member.TrimEnd(';'));
    }

    [Test]
    public async Task The_size_of_a_scalar_is_written_on_the_member()
    {
        var written = Created(
            [],
            "module m; scalar Code extending String(8); entity Item { id: Int @primary; a: Code }"
        );

        await Assert.That(written).Contains("a: String(8)");
    }

    // Without the size, the member that is suggested would need a 'declare' to take it.
    [Test]
    public async Task The_optional_member_that_is_suggested_keeps_the_size()
    {
        var written = Created([Created1 + "}"], Head + "a: String(8); }");

        await Assert.That(written).Contains("make it optional: `a: String(8)?`.");
    }

    [Test]
    [Arguments("a: String(8);", "a: String(20);")]
    [Arguments("a: String(8);", "a: String;")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(12, 2);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(12, 4);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal;")]
    public async Task A_larger_size_or_none_is_altered(string from, string to)
    {
        await Assert
            .That(Created(From(from), Head + to + " }"))
            .IsEqualTo($"module m\n\nalter entity Item {{\n  alter {to.TrimEnd(';')}\n}}\n");
    }

    [Test]
    [Arguments("a: String;", "a: String(20);")]
    [Arguments("a: String(20);", "a: String(8);")]
    [Arguments("a: Decimal;", "a: Decimal(10, 2);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(9, 2);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(10, 3);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(12, 1);")]
    public async Task A_smaller_size_or_a_first_one_is_declared(string from, string to)
    {
        var written = Created(From(from), Head + to + " }");

        await Assert.That(written).Contains("declare {");
        await Assert.That(written).Contains("todo");
    }

    // The column type hides the size from PostgreSQL, and SQLite gets its CHECK all the same.
    [Test]
    [Arguments(
        "module m; alter entity Item { alter a: String(10) @postgres::column_type(\"text\") }"
    )]
    [Arguments(
        "module m; alter entity Item { keep a }",
        "module m; alter entity Item { restore a: String(10) @postgres::column_type(\"text\") }"
    )]
    public async Task A_smaller_size_under_a_column_type_is_refused_in_a_written_file(
        params string[] written
    )
    {
        var created = Created1 + "a: String(50)? @postgres::column_type(\"text\"); }";

        await Assert
            .That(() => Replayed([created, .. written]))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("declare");
    }

    // The size of the key is that of the column of its reference.
    [Test]
    [Arguments("module m; alter entity Item { alter country: String(3)? }")]
    [Arguments(
        "module m; alter entity Item { keep country }",
        "module m; alter entity Item { restore country: String(3)? }"
    )]
    public async Task A_reference_becomes_a_value_of_the_size_of_its_key(params string[] written)
    {
        const string Created =
            "create module m; create entity Country { code: String(3) @primary }; "
            + "create entity Item { id: Int @primary; country: Country? }";

        await Assert.That(() => Replayed([Created, .. written])).ThrowsNothing();
    }

    // The column type hides the size of both keys.
    [Test]
    [Arguments("module m; alter entity Item { alter country: Region? }")]
    [Arguments(
        "module m; alter entity Item { keep country }",
        "module m; alter entity Item { restore country: Region? }"
    )]
    public async Task A_reference_to_a_key_of_a_smaller_size_is_refused(params string[] written)
    {
        const string Created =
            "create module m; "
            + "create entity Country { code: String(3) @primary @postgres::column_type(\"text\") }; "
            + "create entity Region { code: String(2) @primary @postgres::column_type(\"text\") }; "
            + "create entity Item { id: Int @primary; country: Country? }";

        await Assert
            .That(() => Replayed([Created, .. written]))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("declare");
    }

    [Test]
    public async Task A_kept_reference_comes_back_to_a_key_of_a_smaller_size_by_declare()
    {
        const string Key = "code: String(2) @primary @postgres::column_type(\"text\"); ";

        var written = Created(
            [
                "create module m; create entity Country { "
                    + "code: String(3) @primary @postgres::column_type(\"text\") }; "
                    + "create entity Item { id: Int @primary; country: Country? }",
                "module m; alter entity Item { keep country }",
                "module m; declare { alter entity Country { alter " + Key + "} } run {}",
            ],
            "module m; entity Country { "
                + Key
                + "} "
                + "entity Item { id: Int @primary; country: Country?; }"
        );

        await Assert.That(written).Contains("declare {");
    }

    [Test]
    public async Task Force_alone_is_no_change()
    {
        var written = Created(
            From("a: Int @postgres::column_type(\"bigint\", force: true);"),
            Head + "a: Int @postgres::column_type(\"bigint\"); }"
        );

        await Assert.That(written).DoesNotContain("alter");
    }

    [Test]
    public async Task A_recorded_size_is_no_change()
    {
        var written = Created(
            From("a: String(8); b: Decimal(10, 2);"),
            Head + "a: String(8); b: Decimal(10, 2); }"
        );

        await Assert.That(written).DoesNotContain("alter");
    }

    private static string Lines(string member) =>
        $"entity Item {{ id: Int @primary; lines: List<Line>(table: \"item_lines\") }} record Line {{ {member} }}";

    private static string[] FromLines(string member) =>
        [
            "create module m; create entity Item { id: Int @primary; "
                + $"lines: List<record {{ {member} }}>(table: \"item_lines\") }}",
        ];

    // The members of a record are columns of a table, and change as those of an entity do (048).
    [Test]
    [Arguments("a: String(8);", "a: String(20);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(12, 2);")]
    [Arguments("a: String(8);", "a: String;")]
    [Arguments("a: Int @postgres::column_type(\"smallint\", force: true);", "a: Int;")]
    public async Task A_larger_size_of_a_member_of_a_record_is_altered(string from, string to)
    {
        var written = Created(FromLines(from), "module m; " + Lines(to));

        await Assert.That(written).Contains($"alter lines: List<record {{ {to.TrimEnd(';')} }}>");
        await Assert.That(written).DoesNotContain("todo");
        await Assert.That(() => Replayed([.. FromLines(from), written])).ThrowsNothing();
    }

    [Test]
    [Arguments("a: String(20);", "a: String(8);")]
    [Arguments("a: String;", "a: String(8);")]
    [Arguments("a: Decimal(10, 2);", "a: Decimal(12, 1);")]
    [Arguments(
        "a: String(20) @postgres::column_type(\"text\");",
        "a: String(8) @postgres::column_type(\"text\");"
    )]
    [Arguments("a: Int;", "a: Int @postgres::column_type(\"smallint\", force: true);")]
    public async Task A_smaller_size_of_a_member_of_a_record_is_left_to_a_declare(
        string from,
        string to
    )
    {
        var written = Created(FromLines(from), "module m; " + Lines(to));

        await Assert.That(written).Contains("todo");
        await Assert.That(written).Contains("does not hold every value of 'a'");

        await Assert
            .That(() =>
                Replayed([
                    .. FromLines(from),
                    $"module m; alter entity Item {{ alter lines: List<record {{ {to} }}>(table: \"item_lines\") }}",
                ])
            )
            .Throws<InvalidOperationException>()
            .WithMessageContaining("declare");
    }
}
