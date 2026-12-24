# Sessions And Transactions

A session is a connection plus a read identity map: `GetAsync` returns the same instance for a key it already loaded. Beginning or
ending a transaction empties the map. Opening a session does not begin a transaction.

## One Unit, One Commit

Outside a transaction, each unit commits on its own as soon as it completes:

```csharp
await using var session = await factory.OpenSessionAsync();
await session.CreateUser(id, "ada@example.com", DateTime.UtcNow, 1); // already durable
```

A mutation with a `with` block runs several statements, and is still all-or-nothing: if one of them fails, none is kept.

Outside a transaction, `GetAsync` can return an entity as it was loaded before a later mutation of the same session. Only a `with`
block empties the map there, because it runs in a transaction of its own. To read what was just written, use the values the
mutation returns, a query, or a transaction.

## Several Units, One Transaction

Begin a transaction to group units. Every call on the session runs inside it, so nothing has to be passed around:

```csharp
await using var session = await factory.OpenSessionAsync();
await using var transaction = await session.BeginTransactionAsync();

await session.CreateList(listId, "Groceries");
await session.CreateTodo(todoId, "Milk", 0, false, listId);

await transaction.CommitAsync();
```

- Without `CommitAsync`, disposing the transaction or the session rolls everything back.
- If a call fails inside the transaction, `CommitAsync` throws. Dispose the transaction and run the whole unit of work again.
- After the transaction ends, the session goes back to one commit per unit, and can begin another transaction.

## Two Transactions At Once

A session has one connection and so at most one active transaction. Open one session per transaction. Each transaction carries
its session, so the code shows where every call runs:

```csharp
await using var orders = await ordersSession.BeginTransactionAsync();
await using var audit = await auditSession.BeginTransactionAsync();

await audit.Session.RecordAttempt(attemptId);
await audit.CommitAsync(); // kept even if the order fails

await orders.Session.CreateOrder(orderId);
await orders.CommitAsync();
```

## Code That Must Be Atomic Wherever It Runs

`JoinOrBeginTransactionAsync` joins the caller's transaction, or begins one when there is none:

```csharp
static async Task Transfer(ISession session, Guid from, Guid to, int amount)
{
    await using var transaction = await session.JoinOrBeginTransactionAsync();

    await session.Withdraw(from, amount);
    await session.Deposit(to, amount);

    await transaction.CommitAsync();
}
```

When it joined, the commit only reports that this part is done and the outer transaction decides. Leaving without the commit makes
the outer transaction impossible to commit.

## Migrating From `session.CommitAsync()`

Sessions used to begin a transaction when they opened, and `ISession` had `CommitAsync` and `RollbackAsync`. Both were removed, so
every old call site fails to compile. Choose for each one:

| Before | After |
| --- | --- |
| One unit, then `session.CommitAsync()` | Delete the commit. |
| Several units, then `session.CommitAsync()` | `await using var transaction = await session.BeginTransactionAsync();` before them and `transaction.CommitAsync()` after. |
| `session.RollbackAsync()` | Begin a transaction and dispose it without committing, or call `transaction.RollbackAsync()`. |
| Writes with no commit, to discard them | **No compile error, and they are now kept.** Begin a transaction and do not commit it. |
| Several reads that need one snapshot | Under PostgreSQL's default isolation each statement already had its own snapshot, so nothing changes. On SQLite the transaction did give one view: begin one explicitly. |
