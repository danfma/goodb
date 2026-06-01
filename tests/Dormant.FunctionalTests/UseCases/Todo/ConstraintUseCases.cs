using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Feature 012 constraints proven enforced by the live database: a uniqueness constraint and a
/// value-bound check. Each test inserts violating data in a fresh session and asserts the database
/// rejected it with the expected SqlState (23505 unique_violation / 23514 check_violation), so the
/// test cannot pass for an unrelated reason.
/// </summary>
public sealed class ConstraintUseCases
{
    [Test]
    public async Task Duplicate_list_name_is_rejected()
    {
        var name = "dup-" + Guid.NewGuid();

        await using (var session = await PostgresFixture.OpenSessionAsync())
        {
            await session.CreateList(Guid.NewGuid(), name);
            await session.CommitAsync();
        }

        await using var fresh = await PostgresFixture.OpenSessionAsync();
        var ex = await PostgresFixture.Capture(async () =>
        {
            await fresh.CreateList(Guid.NewGuid(), name); // TodoList.name is unique
            await fresh.CommitAsync();
        });

        await Assert.That(ex).IsNotNull();
        await Assert.That(ex!.SqlState).IsEqualTo("23505"); // unique_violation
    }

    [Test]
    public async Task Negative_position_is_rejected()
    {
        var listId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateList(listId, "chk-" + Guid.NewGuid());
            await setup.CommitAsync();
        }

        // Fresh session so the only thing that can fail the commit is the DB check, not a stale tx.
        await using var session = await PostgresFixture.OpenSessionAsync();
        var ex = await PostgresFixture.Capture(async () =>
        {
            // Todo.position has constraint check (position >= 0).
            await session.CreateTodo(Guid.NewGuid(), "bad", -1, false, listId);
            await session.CommitAsync();
        });

        await Assert.That(ex).IsNotNull();
        await Assert.That(ex!.SqlState).IsEqualTo("23514"); // check_violation
    }
}
