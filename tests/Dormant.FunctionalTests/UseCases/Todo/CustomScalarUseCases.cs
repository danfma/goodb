using Dormant.FunctionalTests.Domain.Todo;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Todo;

/// <summary>
/// Feature 012 custom scalar: <c>Todo.title</c> is typed <c>TodoTitle extending String</c> with
/// <c>min_length(1)</c> + <c>max_length(200)</c>. These tests prove the scalar's constraints are
/// inherited by the member and enforced by the live database.
/// </summary>
public sealed class CustomScalarUseCases
{
    private static async Task<Guid> NewListAsync()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var listId = Guid.NewGuid();
        await session.CreateList(listId, "scalar-" + Guid.NewGuid());
        await session.CommitAsync();
        return listId;
    }

    [Test]
    public async Task Empty_title_is_rejected()
    {
        var listId = await NewListAsync();
        await using var session = await PostgresFixture.OpenSessionAsync();

        var ex = await PostgresFixture.Capture(async () =>
        {
            // Inherited min_length(1) → empty title rejected.
            await session.CreateTodo(Guid.NewGuid(), "", 0, false, listId);
            await session.CommitAsync();
        });

        await Assert.That(ex).IsNotNull();
        await Assert.That(ex!.SqlState).IsEqualTo("23514"); // check_violation (scalar's length check)
    }

    [Test]
    public async Task Overlong_title_is_rejected()
    {
        var listId = await NewListAsync();
        await using var session = await PostgresFixture.OpenSessionAsync();

        var tooLong = new string('x', 201); // inherited max_length(200) → rejected.
        var ex = await PostgresFixture.Capture(async () =>
        {
            await session.CreateTodo(Guid.NewGuid(), tooLong, 0, false, listId);
            await session.CommitAsync();
        });

        await Assert.That(ex).IsNotNull();
        await Assert.That(ex!.SqlState).IsEqualTo("23514"); // check_violation (scalar's length check)
    }
}
