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

/// <summary>Feature 101: an index of a migration over the call of a function follows what the call names.</summary>
public sealed class IndexCallReplayTests
{
    private const string Created = """
        create module app
        create function lower(value: String): String = "lower"
        create entity User { id: Int @primary; email: String; name: String }
        """;

    private const string Indexed =
        "module app; alter entity User { add unique(lower(email)); add index(lower(name) desc, id) }";

    [Test]
    public async Task The_index_is_over_the_call()
    {
        var sql = Indexes(Replayed.State(Created, Indexed));

        await Assert.That(sql).Contains("\"user_lower_email_key\"");
        await Assert.That(sql).Contains("(\"lower\"(CAST(\"email\" AS text)))");
        await Assert.That(sql).Contains("(\"lower\"(CAST(\"name\" AS text)) DESC, \"id\")");
    }

    [Test]
    public async Task A_renamed_member_is_renamed_in_the_call()
    {
        const string renamed = "module app; alter entity User { rename email to mail }";

        await Assert
            .That(Indexes(Replayed.State(Created, Indexed, renamed)))
            .Contains("(\"lower\"(CAST(\"mail\" AS text)))");

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Indexed,
                    renamed,
                    "module app; alter entity User { remove index(name: \"user_lower_mail_key\") }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_renamed_module_is_renamed_in_the_call()
    {
        string[] renamed =
        [
            Created,
            "create module shop; create entity Sale { id: Int @primary; code: String; rules { index(app.lower(code)) } }",
            "rename module app to base",
        ];

        await Assert
            .That(Indexes(Replayed.State(renamed)))
            .Contains("(\"lower\"(CAST(\"code\" AS text)))");

        // Only an index that calls the function by the new name of its module keeps it.
        await Assert
            .That(Replayed.Said([.. renamed, "module base; drop function lower"]))
            .Contains("shop.Sale");
    }

    [Test]
    public async Task A_function_that_the_index_of_a_kept_entity_calls_is_not_dropped()
    {
        var said = Replayed.Said(
            Created,
            Indexed,
            "module app; keep entity User",
            "module app; drop function lower"
        );

        await Assert.That(said).Contains("ORM");
        await Assert.That(said).Contains("index");
    }

    [Test]
    [Arguments("drop function lower")]
    [Arguments("alter function lower(value: Int): String = \"lower\"")]
    [Arguments("alter function lower(value: String, size: Int): String = \"lower\"")]
    public async Task A_function_that_an_index_calls_stays_as_it_is_called(string statement)
    {
        var said = Replayed.Said(Created, Indexed, $"module app; {statement}");

        await Assert.That(said).Contains("ORM");
        await Assert.That(said).Contains("index");
    }

    [Test]
    [Arguments("add index(nothing(email))", "is not declared as a function")]
    [Arguments("add index(lower(id))", "is a String, and 'id' is a Int")]
    [Arguments("add index(lower(missing))", "ORM031")]
    [Arguments("add index(lower(lower(email)))", "ORM692")]
    public async Task What_the_schema_refuses_a_migration_refuses(string change, string expected)
    {
        await Assert
            .That(Replayed.Said(Created, $"module app; alter entity User {{ {change} }}"))
            .Contains(expected);
    }

    private static string Indexes(SchemaState state) =>
        string.Join(
            "\n",
            DatabaseLowering
                .Lower(state.Modules, NamingConvention.SnakeCase)
                .Tables.SelectMany(x =>
                    (x.Indexes ?? []).Select(y =>
                        PostgreSqlRenderer.Instance.Render(
                            new CreateIndexStatement(x.Table, y, IfNotExists: false)
                        )
                    )
                )
        );
}
