# Feature 041: session values and policies

A program that serves several tenants has to filter every read and every write by the tenant, and one forgotten `where`
gives another tenant's rows. A policy puts that rule on the table, where PostgreSQL holds it for every statement.

```goql
module school;

session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id)
trait TenantOwned {
    tenant_id: Uuid @default(session::tenant_id);
}

entity Student extending TenantOwned {
    id: Uuid @primary;
    name: String;
}
```

```csharp
await using var session = await sessions.OpenSessionAsync(new SchoolSessionValues { TenantId = tenant });
```

This is a security feature. When in doubt, it refuses. Nothing gives the rows of another tenant, and nothing gives no
rows in silence where the program forgot something.

## The language

### Session values

`session name: Type;` at the level of a module declares a value that a session holds.

- The setting of the database is `module.name`. `@setting("app.tenant_id")` after the type names another one. The name
  is two or more words of letters, digits, `_` and `$`, joined by `.`.
- The types are `String Char Byte Short Int Long Float Double Decimal Bool Uuid DateTime LocalDateTime Date Time`, an
  `alias` of one, or a `scalar` over one (whose constraints are not held on the session value). No `?`, no `Json`, no
  `JsonText`, no collection.
- Two session values of one module may not name one setting, whatever the case of its letters, since PostgreSQL does not
  tell settings apart by case. Those of several modules may when they have one type; the replay of the migrations does
  not ask for it, since the type changes in one statement for each module. Two values of one module may not give one C# property.
- The declarations of a module stand in files of one folder, since the generated record has one namespace.
- `session::name` is a value of that type. It is allowed in `@policy`, `@default` and units, and refused in `@check`.

### Policies

`@policy(condition)` stands in front of an `entity`, an `abstract entity` or a `trait`. `name:` pins the name of the
policy in the database.

- The condition is what `@check` takes, over members of the entity, plus `session::name` of the same module.
- A condition reads at least one session value. One that reads none has nothing that a session has to give, so rule 5
  below could not hold it.
- `@postgres::policy` holds on PostgreSQL only. `@policy` has to hold on every database. `@sqlite::policy` is refused:
  SQLite has no policy.
- PostgreSQL joins permissive policies with `OR`. All the policies that an entity declares or inherits are therefore
  **one** policy in the database, joined with `AND`. A second policy narrows.
- The policy is for reads and writes: `USING` and `WITH CHECK` hold the same condition.
- Its name is `{table}_policy`, or the pinned one. Two pinned names on one entity are refused.
- An entity with a policy of both kinds is as strict as `@policy`.

The value is read as `(SELECT NULLIF(current_setting('school.tenant_id', true), '')::uuid)`. A setting that is not set
reads as `NULL`, which matches no row and passes no `WITH CHECK`. The `(SELECT …)` makes PostgreSQL read it once for
the statement. Measured on PostgreSQL 17 over 400 000 rows of 1 000 tenants:

| Plan | without `SELECT` | with `SELECT` |
| --- | --- | --- |
| index on `tenant_id`, `count(n)` | bitmap index scan, 0.52 ms | bitmap index scan, 0.43 ms |
| read by primary key | index scan, 0.05 ms | index scan, 0.07 ms |
| no index on `tenant_id` | parallel seq scan, 70.9 ms | parallel seq scan, 15.1 ms |

### `@default(session::name)`

An insert that leaves the member out writes the value of the session, bound as a parameter. On PostgreSQL the column
also has the default `NULLIF(current_setting(…), '')::type`, for what inserts without Goodb, cast once more to the type
that `@postgres::column_type` gives the column (044); on SQLite it has none. A
row that exists gets no value from such a default: a migration that adds a required member with one asks for a fill.

A key given to a reference that shares the member (040) has to have the value of the session: one of another tenant throws
`SharedPartMismatchException` before anything is sent.

## C#

For each module with a session value the generator writes `{Module}SessionValues`, a sealed record whose properties are
all `required`. `ISessionFactory.OpenSessionAsync(values)` (or a list, for several modules) fixes them for the life of
the session. An empty text or `null` is refused: the database would read it as no value. So are two records that give one setting two
values.

- A session with values sends them with `set_config(name, value, true)` in front of **every** statement, in one batch
  with it, so in the same round trip and the same transaction. Outside an explicit transaction the batch is its own
  implicit transaction, which lasts while an `await foreach` runs. Sending them with every statement, and not once for
  a transaction, leaves no state that a cancelled or failed first call could get wrong. Never `set_config(…, false)`.
- A unit that touches an entity with a policy, or uses `session::`, and `GetAsync` of such an entity, on a session
  without the values of that module **throws** before sending anything.

## The role (PostgreSQL)

A superuser, a role with `BYPASSRLS` and the owner of a table are not held by a policy. Tables get
`ENABLE ROW LEVEL SECURITY` without `FORCE`, so that migrations see every row. The first use of an entity with a policy
in a data source asks the database, and **throws** when

- `row_security_active` is false for the role (unless the option
  `DangerouslyAllowRoleThatBypassesPolicies` is set), saying which role it is and how to make one;
- the table has no policy of the expected name, which would read as no rows;
- the policy of that name is not the one of the schema: not permissive, not for all commands, not for the role, or
  without the comment that Goodb writes on its own policies (`goodb: <condition>`). A table that existed keeps the
  policy it had, which may be wider than that of the schema;
- another permissive policy of the table applies to the role, which would widen it.

The answer is kept for the data source once it is good.

## SQLite

SQLite has no row level security.

- `@policy`: applying the schema, a migration, or running a unit over such an entity is refused, with an error that
  names `@postgres::policy`.
- `@postgres::policy`: everything runs, **without the isolation**.
- `session::name` works in units and `@default`: the value is bound as a parameter. A session without values throws.

## Warnings

- A reference from an entity with a policy to another with one, whose foreign key does not pair the columns that both
  compare with a session value (`Student(tenant_id: tenant_id)`): PostgreSQL checks foreign keys without policies.
- A `@unique` of an entity with a policy that lacks a column its policy compares: a refused insert tells that the value
  exists in another tenant.

Only `member == session::name`, alone or joined by `&&`, counts as comparing a member. The
member may be a to-one reference, named alone (`shop == session::shop_id`; `shop.id` is refused, as in any check): it is
compared by its column, so a reference that shares it, and a `@unique` over such a reference, hold the tenant too. A `@unique` of an entity whose
policy compares no member this way is warned of too: nothing in it tells tenants apart.

## Schema and migrations

- `EnsureCreatedAsync` enables row level security and creates the policy of each table it creates, in the transaction
  that creates the table. A table that exists is left as it is; the check of the role refuses it if it has no policy.

In the engine of the Goodb Migration Language (031):

- The language has `create session name: Type [@setting("…")];`, `alter session` (the value restated whole) and
  `drop session name;`, in the module of the scope; `@policy` between `create` and `entity`, and `add @policy(…);` and
  `remove @policy(…);` in `alter entity`. A policy is removed by its database prefix, its condition and its `name:`, each as it was declared.
- Replay holds at every statement that what a policy or a default reads is there: a member or a value that one reads is
  not kept, dropped or retyped before it, and the value of `session::` keeps its type while something reads it.
- `apply` turns row security on and creates the policy in the transaction of its migration. A policy is dropped and
  created again, in that transaction, which holds the table locked, only when PostgreSQL changes the type of a column
  that it reads or when the policy itself changes. Any other change of the table leaves it: PostgreSQL follows a
  rename by itself, and a policy whose column was renamed only has its comment written again, where the policy found
  has the comment that Goodb gave it, and the command and permissiveness that go with it. The comment is written again
  too when the table changes name or schema, and when another policy of the table is added, removed or made again. In
  each of these a database that lacks a policy gets it, since it is the protection that the schema declares; a policy
  of that name that a person wrote is left as it is, and `status` says it. The policy of a collection table (048) is the exception to the
  rename: it reads its owner by name, so it is dropped and made again when such a column of the owner, its key
  included, is renamed, and when the table of the owner moves.
- A table whose last policy is removed has row security turned off, unless a policy that Goodb did not write is left.
  A `remove @policy` has to be allowed as a `drop` is (`allowDestructive`).
- `declare` is refused when it changes the policy or the session defaults of a table, or makes a table with one: its
  SQL is that of a person, and Goodb writes neither there. A policy counts whole (its name, where it holds, its
  condition), and so does the column of a session default: a policed table, or such a column, is not renamed there.
- `create` writes what narrows: a new table with its policy, a policy added to an entity. It never removes or changes a
  policy by itself: it writes that as a comment to be decided, as it does with a `drop`. The same holds for a session
  value that goes, or changes while something reads it, and for a member that a policy that stays reads. Drift is what
  `create` would write, those comments included.
- `apply`, once every migration ran, and `status`, for the migrations that the database has, ask PostgreSQL for the policy
  of each table as `baseline` does. A policy that is missing is a warning of `apply`, whose migrations did run, and a
  divergence of `status` (`ORM554`). It changes nothing: a person may have dropped it.

Migrations apply to PostgreSQL and SQLite. SQLite refuses there the migration that gives a table a policy that has to hold
everywhere, and only that one: when it is recorded by `baseline` or `mark`, those after it run, and the program still
refuses the units over that table.

`baseline` and `mark` record migrations without running them. `baseline` lists each table that its policy does not hold (it
is missing, it is not permissive and for all commands with the comment of the schema, or row level security is off) and
changes none; on SQLite, each table with a `@policy`. It names too each permissive policy of the table that the schema does
not have, with its roles, since PostgreSQL joins them with `OR`. Whether one applies to the role of the program is for the
check of the role: the role that migrates is another. `mark` looks at nothing. A later migration that changes the
policy removes the old one only if it is there. The check of the role, on PostgreSQL, refuses such a table at the first use.

A policy that the database had under another name stays when a migration removes that of the schema, and row level security
with it: the table keeps what somebody else restricted.

The order in which migrations came counts for session values and policies as for the rest of the schema (`ORM242`), by what
the database holds: SQLite has neither settings nor policies, so there only the names and types of the session values count.

## Diagnostics

| Code | Severity | What |
| --- | --- | --- |
| ORM355 | error | invalid `session` declaration or `@setting` |
| ORM356 | error | `session::name` that no declaration gives |
| ORM357 | error | `session::` where it is not allowed |
| ORM358 | error | invalid policy |
| ORM359 | error | two names for one policy |
| ORM360 | warning | reference without the columns of both policies |
| ORM361 | warning | `@unique` without the columns of the policy |

## Not protected

The owner of the tables and roles that bypass row level security; a policy altered by hand that keeps the comment of
Goodb; foreign key checks; unique and primary key values;
SQL that a program sends itself; views and functions that run as their owner; and timing. See
`docs/guides/multi-tenancy.md`.

## Parts

1. The language: declarations, expressions, policies, diagnostics.
2. SQL and generated C#.
3. Runtime: sessions, providers, the role check, conformance on PostgreSQL and SQLite.
4. Snapshot and migrations.
5. Grammars and the guide.
