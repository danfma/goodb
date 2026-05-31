using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Feature 009 shaped read: a to-many shape (<c>list_with_items</c>) returns a list with its todos
/// as a nested immutable projection, materialized in a single round-trip via JSON aggregation.
/// </summary>
public sealed class ShapedReadUseCases
{
    [Test]
    public async Task List_with_items_returns_nested_shape()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var listId = Guid.NewGuid();
        await session.CreateList(listId, "shape-" + Guid.NewGuid());
        await session.CreateTodo(Guid.NewGuid(), "alpha", 0, true, listId);
        await session.CreateTodo(Guid.NewGuid(), "beta", 1, false, listId);
        await session.CommitAsync();

        ListWithItemsResult? shape = null;
        await foreach (var row in session.ListWithItems(listId))
        {
            shape = row;
        }

        await Assert.That(shape).IsNotNull();
        await Assert.That(shape!.Items.Count).IsEqualTo(2);
        await Assert.That(shape.Items.Any(i => i.Title == "alpha" && i.Done)).IsTrue();
        await Assert.That(shape.Items.Any(i => i.Title == "beta" && !i.Done)).IsTrue();
    }
}
