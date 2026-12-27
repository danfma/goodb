using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Which statements of a <c>with</c> block go in one batch (053).</summary>
public sealed class StatementRunTests
{
    private const string Schema =
        "module app;\n"
        + "scalar Code extending String;\n"
        + "entity Owner { id: Uuid @primary; name: String; at: DateTime; code: Code; "
        + "raw: String @postgres::column_type(\"citext\"); }\n"
        + "entity Numbered { id: Int @primary @generated; name: String; }\n"
        + "@primary(a, b) entity Pair { a: Int; b: Uuid; }\n"
        + "entity Item { id: Uuid @primary; owner: Owner; at: DateTime; text: String; }\n"
        + "entity Line { id: Uuid @primary; number: Int; }\n"
        + "entity Slot { id: Uuid @primary; pair: Pair; }\n"
        + "session who: String;\n"
        + "entity Entry { id: Uuid @primary; by: String @default(session::who); nick: String?; }\n";

    private const string Batch = "ExecuteBatchAsync(";
    private const string Transaction = "JoinOrBeginTransactionAsync(";

    private const string Owner =
        "with o = (insert Owner x { x.id = id, x.name = name, x.at = at, x.code = code, x.raw = name }";

    private const string Parameters =
        "id: Uuid, item: Uuid, name: String, at: DateTime, code: Code";

    // The key, or a member of a type that comes back as it was given, is the caller's.
    [Test]
    [Arguments("", "i.owner = o, i.at = at, i.text = name")]
    [Arguments(" returning x.name", "i.owner = id, i.at = at, i.text = o")]
    public async Task A_value_that_the_caller_gave_goes_in_one_batch(
        string returning,
        string assignments
    )
    {
        var generated = Generated(
            $"mutation m({Parameters}) {{ {Owner}{returning}) "
                + $"insert Item i {{ i.id = item, {assignments} }} }}"
        );

        await Assert.That(generated).Contains(Batch);
        await Assert.That(generated).DoesNotContain(Transaction);
    }

    // The database may give back a date and time, or what a column of another type holds, changed; and with
    // 'on conflict' the row that was there.
    [Test]
    [Arguments(" returning x.at", "i.owner = id, i.at = o, i.text = name")]
    [Arguments(" returning x.raw", "i.owner = id, i.at = at, i.text = o")]
    [Arguments(
        " on conflict (x.id) update { x.name = name }",
        "i.owner = o, i.at = at, i.text = name"
    )]
    public async Task A_value_that_the_database_may_change_is_waited_for(
        string clause,
        string assignments
    )
    {
        var generated = Generated(
            $"mutation m({Parameters}) {{ {Owner}{clause}) "
                + $"insert Item i {{ i.id = item, {assignments} }} }}"
        );

        await Assert.That(generated).Contains(Transaction);
        await Assert.That(generated).DoesNotContain(Batch);
    }

    [Test]
    public async Task A_key_that_the_database_numbers_is_waited_for()
    {
        var generated = Generated(
            "mutation m(id: Uuid, name: String) { with n = (insert Numbered x { x.name = name }) "
                + "insert Line l { l.id = id, l.number = n } }"
        );

        await Assert.That(generated).Contains(Transaction);
        await Assert.That(generated).DoesNotContain(Batch);
    }

    [Test]
    public async Task The_statements_on_each_side_of_one_that_waits_are_batched()
    {
        var generated = Generated(
            "mutation m(a: Uuid, b: Uuid, c: Uuid, name: String) { "
                + "with n = (insert Numbered x { x.name = name }) "
                + "with first = (insert Line l { l.id = a, l.number = 1 }) "
                + "with second = (insert Line l { l.id = b, l.number = n }) "
                + "insert Line l { l.id = c, l.number = 2 } }"
        );

        // [n, first] | [second, the last]
        await Assert.That(generated.Split(Batch).Length - 1).IsEqualTo(2);
        await Assert.That(generated).Contains(Transaction);
    }

    [Test]
    public async Task The_parts_of_a_composite_key_that_the_caller_gave_go_in_one_batch()
    {
        var generated = Generated(
            "mutation m(a: Int, b: Uuid, id: Uuid) { with p = (insert Pair x { x.a = a, x.b = b }) "
                + "insert Slot s { s.id = id, s.pair = p } }"
        );

        await Assert.That(generated).Contains(Batch);
        await Assert.That(generated).DoesNotContain(Transaction);
    }

    // A literal is the caller's as much as a parameter is.
    [Test]
    public async Task A_literal_is_bound_again_and_not_waited_for()
    {
        var generated = Generated(
            "mutation m(id: Uuid) { with n = (insert Line l { l.id = id, l.number = 7 } returning l.number) "
                + "insert Line k { k.id = id, k.number = n } }"
        );

        await Assert.That(generated).Contains(Batch);
        await Assert.That(generated).DoesNotContain(Transaction);
    }

    // The value of the session is the caller's too, and is bound again.
    [Test]
    public async Task A_value_of_the_session_is_bound_again_and_not_waited_for()
    {
        var generated = Generated(
            "mutation m(id: Uuid, other: Uuid) { with who = (insert Entry e { e.id = id } returning e.by) "
                + "insert Entry f { f.id = other, f.by = who } }"
        );

        await Assert.That(generated).Contains(Batch);
        await Assert.That(generated).DoesNotContain(Transaction);
    }

    // What the binding holds is read as the type of the column, which the value of the caller is not (052).
    [Test]
    public async Task A_value_that_may_be_missing_is_waited_for()
    {
        var generated = Generated(
            "mutation m(id: Uuid, other: Uuid, nick: String?) { "
                + "with n = (insert Entry e { e.id = id, e.nick = nick } returning e.nick) "
                + "insert Entry f { f.id = other, f.nick = n } }"
        );

        await Assert.That(generated).Contains(Transaction);
        await Assert.That(generated).DoesNotContain(Batch);
    }

    private static string Generated(string unit)
    {
        var result = GeneratedOutput.Run(Schema + unit);
        var problems = GeneratedOutput.Messages(result);

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        return GeneratedOutput.Sources(result);
    }
}
