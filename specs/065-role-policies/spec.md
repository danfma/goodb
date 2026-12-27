# Feature 065: a policy for a role

A table that keeps the messages of all tenants has the isolation of 041 for the role of the application. A process that
sends them for every tenant connects with a role of its own, which needs a policy of its own.

```goql
session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id)
@postgres::policy(true, to: "dispatcher", name: "dispatcher_all")
entity Message {
    id: Uuid @primary;
    tenant_id: Uuid @default(session::tenant_id);
    body: String;
}
```

This is no way around policies: the database holds every row, for every role.

## The language

- `to:` names a role, `to: "dispatcher"`, or several, `to: ("relay", "dispatcher")`. The name is taken as written (it is
  quoted in SQL), at most 63 bytes, without control characters. `public` and `none` are refused: a policy for every role has no `to:`.
- `to:` belongs to `@postgres::policy`. `@policy`, which every database has to hold, takes none.
- The condition of a policy with `to:` may read session values or not, so `true` is allowed there, and only there.
- `name:` pins the name in the database. Without one it is `{table}_{roles}_policy`, the roles in ordinal order, cut as
  the names of constraints are. Two policies of an entity may not give one name.
- The policies **without** `to:` stay one policy in the database, joined with `AND`, as in 041. Each policy **with**
  `to:` is a policy of its own. There is at most one of the former in the database, and any number of the latter.
- An entity with a policy `to:` a role has to have one without `to:`. Without it, every other role would read no rows, in
  silence.
- Policies are inherited from an `abstract entity` or a `trait` as in 041.

## What PostgreSQL does with two policies

Permissive policies are joined with `OR`, and the policy without `to:` is for `PUBLIC`, the named roles included. So a
policy with `to:` **adds** rows to what the general one gives its role. It never takes one away. With `G` the general
condition and `R` that of the role, a row is seen, and may be written, by the role when `G OR R`:

| `G` | `R` | the role of `to:` | every other role |
| --- | --- | --- | --- |
| true | true | yes | yes |
| true | false | yes | yes |
| false | true | yes | no |
| false | false | no | no |
| NULL (no setting) | true | yes | no |
| NULL (no setting) | false | no | no |

`G` compares with a setting. A session without values sends none, so `G` is `NULL` for it, and the role gets exactly the
rows of `R`. A session **with** values gets the rows of `R` and those of its values: a narrower `R` does not keep it from
those. Goodb does not take the general policy away from the named roles: it says "every role", and PostgreSQL has no
"every role but". Write a `to:` condition as what the role gets *also*.

`OR` promises no order of evaluation, so no part of it may fail. Goodb reads a setting as
`NULLIF(current_setting(name, true), '')::type`: with `true`, a setting that was never set reads as `NULL` and raises
nothing, and one that was set in an earlier transaction reads as `''`, which `NULLIF` makes `NULL`. A test proves both.

## Roles

PostgreSQL applies a policy `TO r` to a current role that *has the privileges* of `r` (`pg_has_role(r, 'USAGE')`): `r`
itself, a role that inherits from it, and any member after `SET ROLE r`. A member that does not inherit (`NOINHERIT`)
does not have them until it sets the role.

| Question | Rule |
| --- | --- |
| which `to:` policy gives the role rows (PostgreSQL itself) | `USAGE` |
| whether a session without values passes | `USAGE`, and `row_security_active` |
| whether a policy that is not in the schema would widen the role | `MEMBER`, as in 041 |
| whether the general policy governs the role | `USAGE`, as in 041 |

**A role that inherits the dispatcher is the dispatcher.** Granting the role of a `to:` policy to the role of the
application gives the application those rows. Do not.

## What a session needs

A session without the values of a module is refused for a table of that module with a policy, as in 041, unless the
current role has a `to:` policy of the table that reads no session value: its rows need none. A role whose `to:` policies
all read values has to give them. A role that no policy holds (a superuser, `BYPASSRLS`, the owner) is never let through
without values, not even with `DangerouslyAllowRoleThatBypassesPolicies`.

What a unit reads itself as `session::x`, a `@default(session::x)` included, still needs the values.

The role is known only in the database, and can change on a connection (`SET ROLE`). So the question is asked with every
statement that such a session sends, **in the same batch**, in front of the statement: a role that is not let through
fails it, and the statement is not run. A held table costs the round trips it costs today. The refusal has the message of
041. A refusal is a call that failed: a transaction of Goodb is not committed after it. In a transaction of the
application (051) a savepoint stands around the statement, in the same batch, so that the refusal leaves that
transaction usable; rolling back to it is one more round trip, of a refusal alone.
A transaction that the session was not given, as one the connection is in by itself, is ended by the refusal as by any
other statement that fails.

This holds also for a session over a connection of the application (051): such a role passes there, as nothing is set in
the transaction of the application.

SQLite: nothing changes. A session without values is refused there.

## The check of the database

The first use of a table asks in one query, as before. It also refuses when a `to:` policy of the schema is missing, or is
not permissive, for every command, with the comment of Goodb and for exactly its roles. A policy that the schema does not
declare and that applies to the role is refused as before, and the message says that `to:` declares it.

The answer is kept for the data source, as in 041: a program that changes the role on the connections of one data source
gets the answer of the first role for what 041 asks. Whether a session without values passes is asked every time.

## The role has to exist

`migration apply` looks at the roles of all pending migrations before the first one runs, and `EnsureCreatedAsync` at
those of the schema before it changes anything: `ORM523`, as extensions are looked at (043). A role that a `sql` block of
a pending migration would create does not count. Goodb creates no role and gives no `GRANT`.

## Schema and migrations

- `apply` and `EnsureCreatedAsync` create each policy, `TO` its roles, with its comment.
- A table that changes has all its policies dropped and created again around the change, in that transaction.
- In migrations, `@postgres::policy(…, to: …)` is written in front of `create … entity`, and in `add` and `remove` of
  `alter entity`. `remove` names the database, the condition, the `name:` and the roles. A `to:` policy cannot be there
  without the general one at any statement, so it is added after it and removed before it.
- `create` writes a new table with all its policies. A `to:` policy that is added to a table that exists **widens**, so
  `create` writes it as a comment to be decided, as it does with a removal. `status` shows it until it is decided.
- A renamed member is renamed in the condition of every policy. A renamed table renames the derived names.
- `baseline` lists each policy of the schema that the database does not have as written: a `to:` policy also when it is
  not for exactly its roles.

## Diagnostics

| Code | Severity | What |
| --- | --- | --- |
| ORM520 | error | invalid `to:` |
| ORM521 | error | a policy `to:` a role without a policy for every role |
| ORM522 | error | two policies of an entity under one name |
| ORM523 | error | a role of a policy is not in the database (`apply`, `EnsureCreatedAsync`) |

## Not protected

As in 041. Also: a role that was granted the role of a `to:` policy, and a `to:` condition that is wider than meant.

## Before the packages are published

Two parts of the public surface are to be settled while they break nobody:

- What a session leaves to the role travels in `PreparedStatement`, which is otherwise what the build produced. A
  statement as it is admitted, given to `IDbSession`, would make a provider that forgets the question fail to compile.
- `IEntityBinding.PolicyRoles` says again what `PolicedTable.RolePolicies` holds.
