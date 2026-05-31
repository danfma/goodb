using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Reads over the Todo domain: a full-entity query and a flat projection into a distinct generated
/// result type (Feature 009 — the projection contains exactly the requested fields).
/// </summary>
public sealed class QueryUseCases
{
    [Test]
    public async Task Todos_by_list_returns_all()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var listId = Guid.NewGuid();
        await session.CreateList(listId, "query-" + Guid.NewGuid());
        await session.CreateTodo(Guid.NewGuid(), "first", 0, false, listId);
        await session.CreateTodo(Guid.NewGuid(), "second", 1, false, listId);
        await session.CommitAsync();

        var todos = new List<Domain.Todo.Todo>();
        await foreach (var t in session.TodosByList(listId))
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
        await using var session = await PostgresFixture.OpenSessionAsync();
        var listId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        await session.CreateList(listId, "query-" + Guid.NewGuid());
        await session.CreateTodo(todoId, "only", 0, false, listId);
        await session.CommitAsync();

        var rows = new List<TodoTitlesResult>();
        await foreach (var row in session.TodoTitles(listId))
        {
            rows.Add(row);
        }

        await Assert.That(rows.Count).IsEqualTo(1);
        await Assert.That(rows[0].Id).IsEqualTo(todoId);
        await Assert.That(rows[0].Title).IsEqualTo("only");
    }
}
