using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Core CRUD over the Todo domain: insert + read-by-key, update, delete — each a use case run against
/// the shared ephemeral PostgreSQL database and asserted on real data. A session is single-transaction
/// (one commit), so each commit phase uses its own session.
/// </summary>
public sealed class CrudUseCases
{
    [Test]
    public async Task Create_then_get_returns_todo()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();

        await session.CreateList(listId, "crud-" + Guid.NewGuid());
        await session.CreateTodo(todoId, "write the spec", 0, false, listId);
        await session.CommitAsync();

        var loaded = await session.GetAsync<Domain.Todo.Todo>(todoId);
        await Assert.That(loaded).IsNotNull();
        await Assert.That(loaded!.Title).IsEqualTo("write the spec");
        await Assert.That(loaded.Done).IsFalse();
        await Assert.That(loaded.ListId).IsEqualTo(listId);
    }

    [Test]
    public async Task Update_marks_todo_done()
    {
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateList(listId, "crud-" + Guid.NewGuid());
            await setup.CreateTodo(todoId, "ship it", 0, false, listId);
            await setup.CommitAsync();
        }

        await using var session = await PostgresFixture.OpenSessionAsync();
        var affected = await session.CompleteTodo(todoId, true);
        await session.CommitAsync();

        await Assert.That(affected).IsEqualTo(1);
        var reloaded = await session.GetAsync<Domain.Todo.Todo>(todoId);
        await Assert.That(reloaded!.Done).IsTrue();
    }

    [Test]
    public async Task Delete_removes_todo()
    {
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateList(listId, "crud-" + Guid.NewGuid());
            await setup.CreateTodo(todoId, "obsolete", 0, false, listId);
            await setup.CommitAsync();
        }

        await using var session = await PostgresFixture.OpenSessionAsync();
        var affected = await session.DeleteTodo(todoId);
        await session.CommitAsync();

        await Assert.That(affected).IsEqualTo(1);
        var gone = await session.GetAsync<Domain.Todo.Todo>(todoId);
        await Assert.That(gone).IsNull();
    }
}
