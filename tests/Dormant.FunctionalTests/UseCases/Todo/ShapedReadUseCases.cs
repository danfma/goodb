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
        var listId = Guid.NewGuid();
        var listName = "shape-" + Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateList(listId, listName);
            await write.CreateTodo(Guid.NewGuid(), "alpha", 0, true, listId);
            await write.CreateTodo(Guid.NewGuid(), "beta", 1, false, listId);
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<ListWithItemsResult>();
        await foreach (var row in read.ListWithItems(listId))
        {
            rows.Add(row);
        }

        await Assert.That(rows.Count).IsEqualTo(1); // exactly one parent row
        var shape = rows[0];
        await Assert.That(shape.Name).IsEqualTo(listName); // correct parent, not just nested data
        await Assert.That(shape.Items.Count).IsEqualTo(2);
        await Assert.That(shape.Items.Any(i => i.Title == "alpha" && i.Done)).IsTrue();
        await Assert.That(shape.Items.Any(i => i.Title == "beta" && !i.Done)).IsTrue();
    }
}
