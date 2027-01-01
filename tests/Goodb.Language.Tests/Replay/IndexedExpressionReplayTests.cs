using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>Feature 106: an index of a migration over an expression, which a computed member of the schema gave it.</summary>
public sealed class IndexedExpressionReplayTests
{
    private const string Created = """
        create module app
        create function fold(value: String): String = "fold"
        create entity Sale { id: Int @primary; total: Decimal; discount: Decimal?; day: Date; at: DateTime; code: String }
        """;

    private const string Indexed =
        "module app; alter entity Sale { add index((total - (discount ?? 0)) desc, id, name: \"sale_net_idx\") }";

    [Test]
    public async Task The_index_is_over_the_expression()
    {
        await Assert
            .That(Indexes(Created, Indexed))
            .IsEqualTo(
                "CREATE INDEX \"sale_net_idx\" ON \"app\".\"sale\" ((\"total\" - (COALESCE(\"discount\", '0'::numeric))) DESC, \"id\")"
            );
    }

    [Test]
    public async Task A_unique_is_an_index()
    {
        await Assert
            .That(
                Indexes(
                    Created,
                    "module app; alter entity Sale { add unique((total - 1), name: \"sale_net_key\") }"
                )
            )
            .StartsWith("CREATE UNIQUE INDEX \"sale_net_key\"");
    }

    [Test]
    public async Task What_an_entity_is_created_with_is_over_its_expression()
    {
        await Assert
            .That(
                Indexes(
                    "create module app; create entity Sale { id: Int @primary; day: Date; rules { index((day.month + 1), name: \"m\") } }"
                )
            )
            .Contains("\"m\"");
    }

    [Test]
    public async Task A_renamed_member_is_renamed_in_the_expression()
    {
        const string renamed = "module app; alter entity Sale { rename total to gross }";

        await Assert.That(Indexes(Created, Indexed, renamed)).Contains("(\"gross\" - ");

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Indexed,
                    renamed,
                    "module app; alter entity Sale { remove index(name: \"sale_net_idx\") }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_renamed_module_is_renamed_in_the_expression()
    {
        string[] renamed =
        [
            Created,
            "create module shop; create entity Item { id: Int @primary; code: String; rules { index((app.fold(code)), name: \"i\") } }",
            "rename module app to base",
        ];

        await Assert.That(Indexes(renamed)).Contains("\"fold\"(");

        await Assert
            .That(Replayed.Said([.. renamed, "module base; drop function fold"]))
            .Contains("shop.Item");
    }

    // The expression is judged for each function that it calls, and is refused once.
    [Test]
    public async Task What_two_calls_make_wrong_is_said_once()
    {
        var said = Replayed.Said(
            Created,
            "module app; alter entity Sale { add index((fold(code) + fold(day)), name: \"i\") }"
        );

        await Assert.That(said).StartsWith("ORM236 ");
        await Assert.That(said).Contains("a String is expected here, and this is a Date");
        await Assert.That(said.Split("cannot be in an index").Length).IsLessThanOrEqualTo(2);
        await Assert.That(said.Split('\n').Length).IsEqualTo(1).Because(said);
    }

    // The column of 'code' is in the index once, so that the second place would be lost without a word.
    [Test]
    public async Task An_expression_that_is_a_column_is_not_beside_it()
    {
        await Assert
            .That(
                Replayed.Said(
                    Created,
                    "module app; alter entity Sale { add index((code), code, name: \"i\") }"
                )
            )
            .Contains("already");
    }

    [Test]
    public async Task A_function_that_the_expression_calls_is_not_dropped()
    {
        await Assert
            .That(
                Replayed.Said(
                    Created,
                    "module app; alter entity Sale { add index((fold(code)), name: \"i\") }",
                    "module app; drop function fold"
                )
            )
            .Contains("index");
    }

    [Test]
    [Arguments("add index((total - 1))", "ORM510", "takes a name")]
    [Arguments(
        "add index((missing - 1), name: \"i\")",
        "ORM508",
        "member 'missing', which is not defined"
    )]
    [Arguments("add index((at < now()), name: \"i\")", "ORM508", "it reads 'now()'")]
    [Arguments("add index((1 + 1), name: \"i\")", "ORM508", "same value")]
    [Arguments("add index((total - ), name: \"i\")", "ORM230", "expected")]
    [Arguments(
        "add index((total + code), name: \"i\")",
        "ORM508",
        "'+' takes two numbers, not a Decimal and a String"
    )]
    [Arguments(
        "add index((nothing(code)), name: \"i\")",
        "ORM236",
        "'nothing' is not declared as a function"
    )]
    [Arguments("add index((sum(total)), name: \"i\")", "ORM510", "without an aggregate")]
    public async Task What_no_index_is_over_a_migration_refuses(
        string change,
        string code,
        string expected
    )
    {
        var said = Replayed.Said(Created, $"module app; alter entity Sale {{ {change} }}");

        await Assert.That(said).StartsWith(code + " ");
        await Assert.That(said).Contains(expected);
    }

    private static string Indexes(params string[] files) =>
        string.Join(
            "\n",
            DatabaseLowering
                .Lower(Replayed.State(files).Modules, NamingConvention.SnakeCase)
                .Tables.SelectMany(x =>
                    (x.Indexes ?? []).Select(y =>
                        PostgreSqlRenderer.Instance.Render(
                            new CreateIndexStatement(x.Table, y, IfNotExists: false)
                        )
                    )
                )
        );
}
