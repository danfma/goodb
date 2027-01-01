namespace Goodb.Language.Tests.Replay;

/// <summary>A function that gives nothing (110) is called by no line of a migration but a <c>sql</c> block.</summary>
public class FunctionWithoutResultReplayTests
{
    private const string Created = """
        create module app
        create entity Item { id: Int @primary; code: String }
        """;

    [Test]
    [Arguments("create function lock_key(key: Long) = \"lock_key\"", "ORM370")]
    [Arguments("lock_key(1)", "ORM")]
    [Arguments("insert Item i { i.id = 1; i.code = lock_key(1) }", "ORM239")]
    [Arguments("update Item i where i.id == lock_key(1) set { i.code = \"a\" }", "ORM239")]
    public async Task A_migration_calls_it_in_a_sql_block(string line, string code)
    {
        var said = Replayed.Said(Created, "module app\n" + line);
        Console.WriteLine("SAID " + said);

        await Assert.That(said).StartsWith(code);
        await Assert.That(said).Contains("'sql' block");
    }

    [Test]
    public async Task A_sql_block_calls_it()
    {
        var said = Replayed.Said(Created, "module app\nsql { SELECT lock_key(1); }");

        await Assert.That(said).IsEmpty();
    }
}
