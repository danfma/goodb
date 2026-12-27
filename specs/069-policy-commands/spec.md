# Feature 069: a policy of a role for one command

A job that deletes the old rows of every tenant connects with a role of its own. It has to read and delete every row,
and must write none. A `to:` policy of 065 is for every command, which would widen that role.

```goql
session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id)
@postgres::policy(true, to: "janitor", for: "select", name: "janitor_read")
@postgres::policy(true, to: "janitor", for: "delete", name: "janitor_delete")
entity Message {
    id: Int @primary;
    tenant_id: Uuid @default(session::tenant_id);
    body: String;
}
```

What 065 says holds here too; this file says only what changes.

## The language

- `for:` takes one of `"select"`, `"insert"`, `"update"`, `"delete"`, in lower case, and gives one policy `FOR` that
  command. Two commands are two annotations, so each has its own `name:` and maps onto a policy that a database has.
- Without `for:` the policy is for every command, as in 065, and its SQL, name and comment are unchanged.
- `for:` needs `to:`. The policy without `to:` is what isolates every role, on every command. A command that it did not
  hold would be open to every row, or closed to all of them in silence, according to what else the table had.
- The name without `name:` is `{table}_{roles}_{command}_policy`. Two policies of an entity may not give one name
  (`ORM522`).
- An entity with a `to:` policy of any command needs the policy without `to:` (`ORM521`).
- One role may have several policies of one table, for different commands or for the same.
- RESTRICTIVE policies stay out.

The condition is written where PostgreSQL takes it for the command:

| `for:` | `USING` | `WITH CHECK` |
| --- | --- | --- |
| `select`, `delete` | yes | no |
| `insert` | no | yes |
| `update`, or no `for:` | yes | yes |

## What each statement needs

PostgreSQL applies, to one command, the permissive policies of the command and those for all, joined with `OR`, and
where it needs several commands, each of them must pass (documentation of `CREATE POLICY`, table "Policies Applied by
Command Type"). Where a row fails a `USING`, it is mostly left out **in silence**; where it fails a `WITH CHECK`, the
statement fails. A session without values gets `NULL` from the policy without `to:`, so only the policies of the role
count: for each command of a statement, the role needs one.

| Statement that Goodb sends | Commands it needs, on the table |
| --- | --- |
| a query, a subquery, a join, `GetAsync` | `select` |
| a query with `for update`, `for no key update`, `for share` or `for key share`, on a table that it locks | `select`, `update` |
| the same, on a table that it reads and does not lock | `select` |
| `insert` (Goodb returns a row of every insert) | `insert`, `select` |
| `insert … on conflict (…) ignore` | `insert`, `select` |
| `insert … on conflict (…) update` | `insert`, `select`, `update`, also when no row conflicts |
| `update … where …` | `update`, `select` |
| `delete … where …` | `delete`, `select` |
| a table that a mutation reads, and does not write | `select` |

Goodb requires `where` on an `update` and a `delete`, and PostgreSQL asks `select` of a statement that reads a column of
the table. Goodb asks it of every `update` and `delete`, also of one whose condition names no column, or whose optional
filters are all left out. That refuses a little more than PostgreSQL would, and never less.

A statement that was made by hand, as a `PreparedStatement` with `PolicedTables` alone, does not say its commands, and
needs all four. So does one that names a table with no command.

## What a session needs

A session without the values of a module is refused for a table with a policy unless, **for every command that the
statement runs on the table**, a policy of a role that the current role has the privileges of is for that command (or
for all) and reads no session value. The policies may be of several roles.

The question travels in the batch of the statement, as in 065, one for each table and command. The message names the
command. A command that no `to:` policy of the table allows without values is refused by the session before the statement is
sent. Statements that go in one batch (053) are asked about together, each command on each table once and in front of the
first of them, so that none has run when one is refused. In a unit whose statements need values of one another the earlier
ones have run, and the transaction of the unit takes them back. A refusal by the database leaves a transaction of the
application usable, as in 065.

A table whose `to:` policies are all for every command is asked about as before: one question, and the same message.

A session **with** values is not asked: it gets the rows of its values and those of the policies of its role.

## The check of the database

The first use of a table also compares the command of each `to:` policy. A policy of a role for another command than the
schema says is refused, as one that is missing is. The policy without `to:` has to be for every command.

## Schema and migrations

- `apply` and `EnsureCreatedAsync` create each policy `FOR` its command.
- `add` and `remove` of `alter entity` name `for:` as they name the roles: `remove` finds the policy by database,
  condition, `name:`, roles and command.
- `create` writes a `to:` policy that is added to a table that exists as a comment to be decided, whatever its command.
- `baseline` lists a policy of the schema that the database does not have for that command and those roles. What the
  database has and the schema does not declare is treated as before.

## The public surface

- `PolicyCommands`, a set of the four commands.
- `RolePolicy.Commands`: all of them, or the one of `for:`.
- `PreparedStatement.PolicedCommands`: the commands that the statement runs on each table that has a policy of one
  command. A table that is not listed is taken to need all four.
- `PolicedTable.RolesWithoutValues` takes the command that is asked about.
- `TableLeftToRole.Command`.

## Diagnostics

| Code | Severity | What |
| --- | --- | --- |
| ORM535 | error | invalid `for:`: not one of the four, or without `to:` |
