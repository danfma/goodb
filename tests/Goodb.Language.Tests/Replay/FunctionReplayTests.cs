using System.Linq;

namespace Goodb.Language.Tests.Replay;

/// <summary>Functions of the database in the migration language (066).</summary>
public class FunctionReplayTests
{
    private const string Created = """
        create module app
        create function new_code(prefix: String): String = "public.new_code"

        create entity Item {
          id: Int @primary
          code: String @default(new_code("A"))
        }
        """;

    [Test]
    public async Task A_created_entity_holds_the_call_of_its_default()
    {
        var sql = Replayed.Sql(Replayed.State(Created));

        await Assert.That(sql).Contains("DEFAULT \"public\".\"new_code\"(CAST('A' AS text))");
    }

    [Test]
    public async Task A_function_under_another_name_changes_what_the_column_calls()
    {
        var sql = Replayed.Sql(
            Replayed.State(
                Created,
                "module app\nalter function new_code(prefix: String): String = \"other\""
            )
        );

        await Assert.That(sql).Contains("DEFAULT \"other\"(CAST('A' AS text))");
    }

    // A schema is refused such a name (#338), and a migration that was applied before has to be read all the same.
    [Test]
    public async Task A_migration_that_names_syntax_of_PostgreSQL_is_still_read()
    {
        var said = Replayed.Said(
            Created,
            "module app\ncreate function first_of(a: Int?, b: Int): Int = \"coalesce\"",
            "module app\ndrop function first_of"
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    [Arguments("create function new_code(): String = \"x\"")]
    [Arguments("alter function missing(): String = \"x\"")]
    [Arguments("alter function new_code(prefix: Int): String = \"public.new_code\"")]
    [Arguments("drop function missing")]
    [Arguments("drop function new_code")]
    [Arguments("alter entity Item { add other: String @default(missing()) }")]
    [Arguments("alter entity Item { keep code }\ndrop function new_code")]
    public async Task What_would_leave_a_default_without_its_function_is_refused(string change)
    {
        var said = Replayed.Said(Created, "module app\n" + change);

        await Assert.That(said).Contains("ORM236");
    }

    [Test]
    public async Task A_renamed_module_keeps_the_defaults_and_their_functions()
    {
        var sql = Replayed.Sql(Replayed.State(Created, "rename module app to shop"));

        await Assert.That(sql).Contains("DEFAULT \"public\".\"new_code\"(CAST('A' AS text))");
    }

    [Test]
    [Arguments("alter entity Item { keep code }\nrename entity Item to other.Item")]
    [Arguments("rename entity Item to other.Item")]
    public async Task An_entity_does_not_move_away_from_the_function_of_its_default(string change)
    {
        var said = Replayed.Said(Created, "create module other\nmodule app\n" + change);

        await Assert.That(said).Contains("ORM236");
    }

    [Test]
    public async Task A_function_that_nothing_calls_is_dropped()
    {
        var state = Replayed.State(
            Created,
            "module app\nalter entity Item { drop code }\ndrop function new_code"
        );

        await Assert.That(state.Modules.Single().ModuleFunctions).IsEmpty();
    }
}
