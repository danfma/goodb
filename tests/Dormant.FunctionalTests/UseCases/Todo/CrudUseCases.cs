using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Core CRUD over the Todo domain: insert + read-by-key, update, delete. A session is
/// single-transaction (one commit), so each commit phase uses its own session; read-backs use a
/// fresh session too, proving the row was actually committed to PostgreSQL (not served from
/// in-session state).
/// </summary>
public sealed class CrudUseCases
{
    [Test]
    public async Task Create_then_get_returns_todo()
    {
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateList(listId, "crud-" + Guid.NewGuid());
            await write.CreateTodo(todoId, "write the spec", 0, false, listId);
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var loaded = await read.GetAsync<Domain.Todo.Todo>(todoId);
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

        int affected;
        await using (var update = await PostgresFixture.OpenSessionAsync())
        {
            affected = await update.CompleteTodo(todoId, true);
            await update.CommitAsync();
        }

        await Assert.That(affected).IsEqualTo(1);
        await using var read = await PostgresFixture.OpenSessionAsync();
        var reloaded = await read.GetAsync<Domain.Todo.Todo>(todoId);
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

        int affected;
        await using (var delete = await PostgresFixture.OpenSessionAsync())
        {
            affected = await delete.DeleteTodo(todoId);
            await delete.CommitAsync();
        }

        await Assert.That(affected).IsEqualTo(1);
        await using var read = await PostgresFixture.OpenSessionAsync();
        var gone = await read.GetAsync<Domain.Todo.Todo>(todoId);
        await Assert.That(gone).IsNull();
    }
}
