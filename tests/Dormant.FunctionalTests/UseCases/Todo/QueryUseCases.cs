using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Reads over the Todo domain: a full-entity query and a flat projection into a distinct generated
/// result type (Feature 009). Writes commit in their own session; the read runs in a fresh session
/// (a session is one transaction — reads after a commit belong to a new session).
/// </summary>
public sealed class QueryUseCases
{
    [Test]
    public async Task Todos_by_list_returns_all()
    {
        var listId = Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateList(listId, "query-" + Guid.NewGuid());
            await write.CreateTodo(Guid.NewGuid(), "first", 0, false, listId);
            await write.CreateTodo(Guid.NewGuid(), "second", 1, false, listId);
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var todos = new List<Domain.Todo.Todo>();
        await foreach (var t in read.TodosByList(listId))
        {
            todos.Add(t);
        }

        await Assert.That(todos.Count).IsEqualTo(2);
        await Assert.That(todos[0].Title).IsEqualTo("first"); // order by position asc
        await Assert.That(todos[1].Title).IsEqualTo("second");
    }

    [Test]
    public async Task Todo_titles_projects_id_and_title()
    {
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateList(listId, "query-" + Guid.NewGuid());
            await write.CreateTodo(todoId, "only", 0, false, listId);
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<TodoTitlesResult>();
        await foreach (var row in read.TodoTitles(listId))
        {
            rows.Add(row);
        }

        await Assert.That(rows.Count).IsEqualTo(1);
        await Assert.That(rows[0].Id).IsEqualTo(todoId);
        await Assert.That(rows[0].Title).IsEqualTo("only");
    }
}
