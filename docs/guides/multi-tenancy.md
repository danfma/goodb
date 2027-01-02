# Multi-Tenancy With Session Values And Policies

**SQLite does not isolate tenants.** A schema with `postgres::policy` runs on SQLite, and every session there reads and
writes the rows of every tenant. Only PostgreSQL holds a policy. If other databases must never run without it, write
`policy`, which SQLite refuses: a project whose `GoodbDatabases` is `Sqlite` alone does not build with it (`ORM696`).

## The Schema

```goql
module school

session tenant_id: Uuid

trait TenantOwned {
  tenant_id: Uuid @default(session.tenant_id)

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}

entity Student extending TenantOwned {
  id: Uuid @primary
  name: String
}
```

- `session tenant_id: Uuid` declares a value that a session holds. The setting of the database is `school.tenant_id`;
  `@setting("app.tenant_id")` after the type names another one, for a database that already has policies of this kind.
  The type is a value type, without `?`.
- `session.tenant_id` reads it, in `policy`, `@default` and units. It is the value of the module that wrote it;
  `module.session.tenant_id` reads that of [another module](#one-tenant-for-several-modules).
- `postgres::policy(condition)` holds on PostgreSQL only. `policy(condition)` has to hold on every database. The
  condition is what `check` takes, plus `session.name`, and reads at least one session value. `name:` pins the name of the
  policy.
- A policy stands in the `rules` block of an `entity`, an `abstract entity` or a `trait`. It governs reads and writes.
- All the policies without [`to:`](#a-role-that-serves-every-tenant) that an entity declares or inherits are **one**
  policy, joined with `AND`: a second one narrows.

<!-- example:define tenant_session goql
module school;

session tenant_id: Uuid;
-->

<!-- example:define tenant_owned goql
module school;

session tenant_id: Uuid;

trait TenantOwned {
  tenant_id: Uuid @default(session.tenant_id);

  rules {
    postgres::policy(tenant_id == session.tenant_id);
  }
}
-->

<!-- example:uses tenant_owned -->
```goql
session clearance: Int

entity Secret extending TenantOwned {   // its own tenant, and no higher than its clearance
  id: Int @primary
  level: Int

  rules {
    postgres::policy(level <= session.clearance)
  }
}
```

## The Program

The generator writes one record for the session values of each module, with every property `required`:

```csharp
var sessions = GoodbPostgres.CreateSessionFactory(applicationConnectionString);

await using var session = await sessions.OpenSessionAsync(new SchoolSessionValues { TenantId = tenant });
var students = session.ListStudents(); // the students of this tenant
```

Take the tenant from what you have authenticated, never from what the request says about itself. The values stay for the
life of the session; open another session for another tenant. A program with session values in several modules passes a
list of records.

A session without values **throws**, before anything is sent, on a unit that touches a policed entity or uses
`session.`, and on `GetAsync` of such an entity. It does not give an empty result.

The values are sent as `set_config(name, value, true)` in front of every statement, in the same batch. They last for that
transaction only, so nothing stays on a pooled connection, behind PgBouncer in transaction mode as well.

An application that keeps its own connection, and already sets these values itself, gives them to
[the session over that connection](#over-a-connection-that-sets-the-values-itself).

A tenant may be kept in a column of [another type](custom-types-and-database-features.md#column-types), such as
`tenant_id: Uuid @postgres::column_type("varchar(36)") @default(session.tenant_id)`: the session value stays a `Uuid`,
and Goodb casts it where it meets the column.

An `insert` that leaves out a member with `@default(session.name)` writes the value of the session. A key of another tenant,
given to a reference that shares the tenant, throws `SharedPartMismatchException` before anything is sent. So does an
`update` whose `where` says the tenant (`where p.tenant_id == session.tenant_id && p.id == id`). A policy does not count:
an `update` that does not say the tenant can only compare the key with the row, so the statement throws the same
exception, and [its transaction is over](shapes-joins-and-subqueries.md#a-key-of-another-owner).

### One Tenant For Several Modules

Declare the value once, with the trait that reads it, and extend the trait from every module:

```goql
module common

session tenant_id: Uuid

trait Tenanted {
  tenant_id: Uuid @default(session.tenant_id)

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

<!-- example:goql schema/common.goql
module common;

session tenant_id: Uuid;

trait Tenanted {
  tenant_id: Uuid @default(session.tenant_id);

  rules {
    postgres::policy(tenant_id == session.tenant_id);
  }
}
-->
```goql
module orders

entity Order extending common.Tenanted {
  id: Uuid @primary
}

query order_count() {
  select count(from o in Order where o.tenant_id == common.session.tenant_id)
}
```

- `session.name` in a trait or an abstract entity is the value of **its** module, whoever extends it. `common.session.tenant_id` reads
  it by its name from any other module, wherever `session.name` may stand.
- The setting is that of the module that declares it, here `common.tenant_id`. `orders` has no value of its own, and so no record:
  a session is opened with `new CommonSessionValues { TenantId = tenant }`.
- A name that the module does not declare is `ORM356`, which says which modules have it. Goodb never looks for it in another module by
  itself.
- `orders.session.tenant_id` and `common.session.tenant_id`, where both are declared, are two values with two settings. A table
  whose policies read both needs both records, and is refused before anything is sent where one is missing.
- In a unit, a row, a parameter or a `let` called `common` comes before the module: give it another name.

Modules may also declare the value each, and read one setting: `session tenant_id: Uuid @setting("app.tenant_id")`, with the same
type. `OpenSessionAsync` then refuses two records that give it different values. To go from there to one declaration, give it the
same `@setting`: [the policies of the database stay as they are](#migrations).

### The Tenant In The Key

The tenant may lead a key of several members, and still be left to the session:

<!-- example:uses tenant_session -->
```goql
entity Operation {
  tenant_id: Uuid @default(session.tenant_id)
  id: Uuid
  name: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    primary(tenant_id, id)
  }
}
```

An `insert` writes `id` and `name`; the tenant is that of the session, and one that the unit writes wins. What the
mutation returns, and a `with` binding of it, hold the whole key. `matched by o.tenant_id, o.id` finds the row of the
tenant, and a reference that shares the part (`operation: Operation by (tenant_id shared, id)`) compares its key with the
session. `GetAsync` takes the whole key from the caller: `session.GetAsync(new OperationKey(tenant, id))`. A key of one member takes no
session value (`ORM156`), since every row of a session would have it.

## Over A Connection That Sets The Values Itself

A database that already keeps its tenants apart by row level security, used by a program that sets the settings in its own
transactions, can use Goodb beside its present data access. Give [the session over your
connection](sessions-and-transactions.md#in-a-transaction-that-is-already-open) the values that you set:

```csharp
await using var transaction = await connection.BeginTransactionAsync();
await SetTenantAsync(connection, transaction, tenant); // yours: set_config('school.tenant_id', …, true)

await using var session = GoodbPostgres.CreateSession(
    connection, transaction, new SchoolSessionValues { TenantId = tenant });
```

Goodb **writes none of them**. Before each statement that depends on them, one over a policed table or of a unit that reads
`session.`, it reads `current_setting(name, true)` of **every** value of the session and compares it with the one that you
gave. One that is missing, empty or different throws `InvalidOperationException` before the statement runs. The message
names the setting and shows no value, and your transaction goes on.

- **It costs no round trip.** The comparison travels in front of the statement, in the same batch and inside a savepoint
  that is released before the statement runs. Only a refusal takes more, to undo the savepoint and to say what is wrong.
- Nothing is remembered between calls: you may change a setting, or roll back a savepoint that restores the former one, at
  any moment. Statements of a mutation that travel together are compared once, before the first of them, and none runs when
  the values are refused.
- The values are parameters of that comparison, so a server that logs the parameters of every statement logs them there, as
  it does for your own `set_config`. A refusal is an error in the log of the server, which has them too where
  `log_parameter_max_length_on_error` is not `0`.
- A transaction is required (`ArgumentException` without one), since a value set for it is gone outside it. A value set for
  the whole connection (`set_config(…, false)`) is accepted when it is equal, as your policy reads it.
- The role is checked as on any session. A session over a connection asks it once for each table, with the first statement that reads it, so a `SET ROLE` afterwards
  is not seen by that session: open another.
- SQL of your own that you send through the session is not compared, nor is a statement that touches no policed table in a
  unit that reads no session value.
- **Goodb does not see what the database reaches by itself.** A `function` that a unit calls, an
  [`external view`](custom-types-and-database-features.md#external-views), or a trigger may read a policed table: its policies then apply to what you set, and nothing is compared.
- **The policy of the schema has to be on the table.** The check of the role asks for it by its name and by the comment that
  Goodb writes, so a policy that you wrote by hand is not it. Run for the table the statements of the policy that
  `goodb migration script` gives. A permissive policy of yours left beside it is refused too, as PostgreSQL would join the
  two with `OR`: drop it, or make it restrictive.

The texts are compared as they are. Set each value in the form that Goodb writes; another form of the same value, as a
`Uuid` in upper case, is refused.

| Type | Form | Example |
| --- | --- | --- |
| `String` | as it is | `acme` |
| `Char` | the character | `a` |
| `Bool` | `true` or `false` | `true` |
| `Byte` `Short` `Int` `Long` | invariant, no separators | `-42` |
| `Float` `Double` | .NET round-trip (`R`), invariant | `1.5`, `1E+20` |
| `Decimal` | invariant, with the scale of the value given | `1.50` |
| `Uuid` | lower case, with hyphens | `0199c1a0-1111-7000-8000-000000000abc` |
| `Date` | `yyyy-MM-dd` | `2026-12-27` |
| `Time` | `HH:mm:ss.ffffff` | `08:05:00.000000` |
| `DateTime` | UTC, `yyyy-MM-ddTHH:mm:ss.ffffffZ` | `2026-12-27T08:05:00.000000Z` |
| `LocalDateTime` | `yyyy-MM-ddTHH:mm:ss.ffffff` | `2026-12-27T08:05:00.000000` |

A `scalar` or `alias` has the form of its type, and a scalar with `@csharp` that of what its converter gives the database.

On SQLite nothing is compared and nothing is isolated: a unit binds the value that it reads.

## The Roles

A superuser, a role with `BYPASSRLS` and **the owner of a table** are not held by a policy. Use two roles:

- one that owns the tables and applies the schema or the migrations;
- one that the application connects with.

```sql
CREATE ROLE app LOGIN PASSWORD '…' NOSUPERUSER NOBYPASSRLS;
GRANT USAGE ON SCHEMA school TO app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA school TO app;
ALTER DEFAULT PRIVILEGES IN SCHEMA school GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app; -- tables to come
```

Run `ALTER DEFAULT PRIVILEGES` as the role that will create the tables. Grant no `TRUNCATE`: policies do not apply to it.

The first use of a policed entity in a data source asks the database and **throws** when the role is not held, when the
table has no policy of the expected name, when that policy is not the one of the schema, when a policy of a `to:` is
missing or is for other roles, or when another permissive policy of the table, which the schema does not declare with
`to:`, applies to the role (PostgreSQL would join them with `OR`). Goodb knows its own policy by the comment
it writes on it, which holds the condition: after a change of the condition, migrate, or the program refuses to run. It
does not compare the expression that the database holds, so an `ALTER POLICY` by hand that keeps the comment is not
noticed. A good answer is kept for the life of the data source: a policy dropped later, or a role
given `BYPASSRLS` later, is not noticed until the program starts again.

The refusal of a role that no policy holds can be turned off, for a tool that has to see every tenant:

```csharp
var sessions = GoodbPostgres.CreateSessionFactory(
    ownerConnectionString,
    new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true });
```

### Holding The Owner Too (`force: true`)

Where the application connects as the owner of its tables (a role with `NOSUPERUSER NOBYPASSRLS`), or where defense in
depth requires the owner to be held by the policy too, add `force: true` to a general `postgres::policy`:

<!-- example:uses tenant_session -->
```goql
entity Venue {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  name: String

  rules {
    postgres::policy(tenant_id == session.tenant_id, force: true)
  }
}
```

- Goodb emits `ALTER TABLE … FORCE ROW LEVEL SECURITY` together with `ENABLE ROW LEVEL SECURITY`. PostgreSQL then holds
  the table owner to the policy, and Goodb's session accepts that owner (without `DangerouslyAllowRoleThatBypassesPolicies`).
- Superusers and roles with `BYPASSRLS` are still never held and are still refused.
- `force:` takes `true` alone, on `postgres::policy` without `to:` (`ORM583` on `policy`, with `to:`, or with any
  other value such as `false`).
- It is inherited from an `abstract entity` or `trait` and by the table of a collection (`table:`), just as the policy is.
  A child cannot take it off. `status`, `apply` and `baseline` check `FORCE ROW LEVEL SECURITY` on each table of a
  collection of a forced entity too, naming every table whose `FORCE` is off.
- `to:` and `for:` policies may stand beside a forced general policy: because the general policy is `FOR ALL`, the owner
  with session values keeps all four commands (`select`, `insert`, `update`, `delete`), while without session values it is
  governed per command by any `to:` role whose privileges it holds.
- Foreign keys and unique constraints are still checked by PostgreSQL across every row, bypassing RLS.
- On SQLite, `force: true` does nothing, as with every `postgres::policy`.
- Any PostgreSQL migration with a data statement, column fill, added column with `@default(f())`, SQL check
  (`language: "sql"`), or `sql` block runs with `SET LOCAL row_security = off`
  (or `SET row_security = off` in a `without transaction` migration), so PostgreSQL fails loudly (`42501`) instead of
  silently seeing zero rows: for a `sql` block touching a forced table, for a statement reaching a table whose `FORCE`
  is not declared in the schema, for a migrator that is neither the table owner nor `BYPASSRLS` over any policed table
  (with or without `force: true`), and for an old `sql` block that does `SET ROLE` to such a role and writes. Migrate
  as the table owner or as a role with `BYPASSRLS`; a `SET [LOCAL] row_security = on` inside a `postgres::sql` block
  lasts until the end of that block, after which Goodb restores `row_security = off` before the next change in both
  `apply` and `script` (with or without a transaction). Goodb's own fills, foreign-key additions, and `.goml` data statements over
  declared forced tables conditionally lift and restore `FORCE` inside the migration's transaction only where
  `relforcerowsecurity` is true and the role does not bypass RLS, keeping the prior state on commit and on rollback.

## A Role That Serves Every Tenant

A table of outgoing messages (an outbox) keeps the messages of all tenants. The application writes and reads those of its
tenant; a dispatcher, a process that connects with a role of its own, sends them all:

```goql
module school

session tenant_id: Uuid

entity Message {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  body: String
  sent: Bool

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "dispatcher", name: "dispatcher_all")
  }
}

query pending_messages(count: Int) {
  from m in Message
  where m.sent == false
  order by m.id
  take count
  lock m to delete skip locked
  select m
}
```

```sql
CREATE ROLE dispatcher LOGIN PASSWORD '…' NOSUPERUSER NOBYPASSRLS;
GRANT USAGE ON SCHEMA school TO dispatcher;
GRANT SELECT, UPDATE ON school.message TO dispatcher;
```

Goodb creates no role and gives no `GRANT`. The role has to exist before `migration apply` or `EnsureCreatedAsync`
(`ORM523`). The dispatcher needs no session values:

```csharp
await using var session = await dispatcherSessions.OpenSessionAsync();
await using var transaction = await session.BeginTransactionAsync();

foreach (var message in await session.PendingMessages(20))
{
    // send it
}
```

- `to:` names a role or several (`to: ("relay", "dispatcher")`), with `postgres::policy` only. An entity with such a
  policy needs one without `to:` too, or the other roles would read nothing.
- **A policy with `to:` adds rows, and never takes one away.** PostgreSQL joins permissive policies with `OR`, and the
  policy without `to:` is for every role. A dispatcher with `to:` `level > 2` and a session of a tenant reads the rows of
  level 3 and above, and those of the tenant.
- A session without values passes for a role whose `to:` policy reads no `session.` value. A role whose `to:` policy reads one
  gives its values, as the application does. What a unit reads itself as `session.x`, a `@default(session.x)` included,
  still needs them.
- A role has the policy when it **has the privileges** of the role of `to:`: the role itself, a role that inherits from
  it, or a member after `SET ROLE`. **Never grant the dispatcher role to the role of the application**: the application
  would read every tenant.
- Where the tenant is a reference to an entity with a policy of its own, the dispatcher reads its key (`j.tenant.id`)
  without a policy with `to:` on that entity: the key is in the row. For its name, or any other member, that entity needs
  the policy too.
- The role is asked for with every statement that such a session sends, in the same batch, so `SET ROLE` and `RESET ROLE`
  on a pooled connection are followed. A held table costs no further round trip. The other checks of a table are asked
  once for a data source, so give each role its own.
- `create` writes a `to:` policy that is added to a table as a comment: it widens, so a person decides. A new table is
  written with all its policies.

### A Policy For One Command

A job that deletes old rows of every tenant has to read and delete them, and must write none. `for:` gives one policy
for one command of the database:

```goql
module school

session tenant_id: Uuid

entity Message {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  body: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "janitor", for: "select", name: "janitor_read")
    postgres::policy(true, to: "janitor", for: "delete", name: "janitor_delete")
  }
}

mutation forget_message(id: Uuid) {
  delete Message m
  where m.id == id
}
```

- `for:` takes one of `"select"`, `"insert"`, `"update"`, `"delete"`, and needs `to:`. The policy without `to:` is what
  keeps every role apart, on every command. Two commands are two policies, each with its own `name:`.
- Without `name:`, the name is `{table}_{roles}_{command}_policy`.
- **A statement needs every command that PostgreSQL applies to it**, and a session without values passes only when the
  role has, for each one, a policy that reads no session value:

| The unit | The role needs |
| --- | --- |
| a query, `GetAsync` | `select` |
| `lock … to …`, on the tables that are locked | `select`, `update` |
| `insert`, also with `else discard` or `else keep` | `insert`, `select` (the row is returned) |
| `insert … else update` and `update … matched by … else insert` | `insert`, `select`, `update`, also when no row conflicts |
| `update` | `update`, `select` (its `where` reads) |
| `delete` | `delete`, `select` |
| a table that a unit reads and does not write | `select` |

Without one of them, PostgreSQL would often touch no row and say nothing, so the unit is refused, with the command that
is lacking. The janitor above runs `forget_message`, and an `update` of it is refused. With the values of a tenant, the
janitor writes the rows of that tenant, as any role does.

## Tables, References And Unique Values

`EnsureCreatedAsync` creates each table and its policy in one transaction. It adds no policy to a table that exists.

A query that [locks rows](shapes-joins-and-subqueries.md#row-locks) gets those that also pass the policies of `update`. The policy
of Goodb holds for every command, so this differs only where the database has another one.

A unit that reads [the key of a reference alone](shapes-joins-and-subqueries.md#the-key-of-a-reference) does not join its target,
so the policy of the target filters nothing there: the policy of the entity that refers is what holds its rows.

A [collection with a table of its own](references-and-collections.md#collections-with-a-table-of-their-own) of a policed entity has
a policy too, which reaches an item only where the row of its owner is. The application's role needs the same rights on
these tables as on that of the owner, and with `schema:` also `USAGE` on that schema. An entity with a `for:` policy takes no
such collection (`ORM552`).

PostgreSQL checks foreign keys **without** policies. A reference to a policed entity by its id alone lets one tenant
point at a row of another. Put the tenant in the reference and in the key that it refers to:

<!-- example:uses tenant_owned -->
```goql
entity Student extending TenantOwned {
  id: Uuid @primary

  rules {
    unique(tenant_id, id)
  }
}

entity Mark extending TenantOwned {
  id: Uuid @primary
  student: Student by (tenant_id shared, id)
}
```

The tenant may be a reference itself, and part of the key. The policy names the reference, which stands for the key that it
holds; `shop.id` is not accepted there:

<!-- example:goql
session shop_id: Uuid;

entity Shop {
  id: Uuid @primary;
}
-->
```goql
entity Shelf {
  shop: Shop
  id: Uuid

  rules {
    postgres::policy(shop == session.shop_id)
    primary(shop, id)
  }
}
```

The build warns about a reference without them (`ORM360`). It warns about a `unique` constraint without the columns that
the policy compares (`ORM361`): a refused insert would tell that the value exists in another tenant. A reference that
shares the tenant holds its column, so a `unique` over that reference has it. The same holds of the `per:` of a
[`postgres::no_overlap`](types-and-constraints.md#periods-that-do-not-overlap). Only `member == session.name`, alone or
joined by `&&`, counts as comparing a member.

#### A Value That Is Unique Among All Tenants

Some values are unique among all tenants on purpose, as they say which tenant it is: a subdomain, the e-mail of a login, the hash
of a token. `across_tenants: true` says so, and turns `ORM361` off for that rule alone:

```goql
session tenant_id: Uuid

entity Storefront {
  id: Uuid @primary
  tenant_id: Uuid
  subdomain: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    unique(subdomain, across_tenants: true)
  }
}
```

- It changes no SQL, no name and no `matched by`, and `goodb migration create` sees no change when it is added or taken away. A
  migration does not have it.
- A `unique` of any form and a `postgres::no_overlap` take it, in `rules`. A member with `@unique` that is meant so is written there.
- It is an error where there is nothing to warn of (`ORM706`): in an entity without a policy, and in a rule that has the member that the
  policy compares. `across_tenants: false` is refused (`ORM109`): leave the word out.
- A rule of a trait or an abstract entity is judged in each entity that inherits it. Where only some of them have a policy, write the rule in
  each entity.

### An Index Over A Call

For a role that a policy holds, PostgreSQL evaluates the policy before any function that is not `LEAKPROOF`, and `lower`, `upper`,
`trim`, `length` and most functions are not. So [an index over a call](types-and-constraints.md#an-index-over-a-function), as
`index(tenant_id, lower(email))`, is not searched by the call: `where lower(a.email) == lower(email)` reads all the rows of
the tenant and filters them. The result is right, and a `unique` with the call still refuses the second value. The build
does not warn about it.

`??` does not read as a call and is in the same case: with `index(tenant_id, moment)` over a
[computed member](types-and-constraints.md#an-index-over-a-computed-member) `moment { this.sent_at ?? this.created_at }`, neither `where p.moment in moments` nor
`where p.moment >= day` is searched by `moment` for such a role. Both read all the rows of the tenant. The index still gives
`order by p.moment`: with a `take`, only the first rows are read.

Let the table keep the value, with [`@stored`](types-and-constraints.md#a-computed-member-that-the-table-keeps), and index that
member. It is a column, so the policy and the search are both in the index, and only the rows that it finds are read:

<!-- example:uses tenant_owned -->
<!-- example:allow-warning ORM066 -->
```goql
entity Account extending TenantOwned {
  id: Uuid @primary
  email: String

  rules {
    unique(tenant_id, email_key)
  }
}

extension Account {
  email_key @stored { lower(this.email) }
}

mutation add_account(id: Uuid, email: String) {
  insert Account a { a.id = id; a.email = email }
}

query account_by_email(email: String) {
  from a in Account
  where a.email_key == lower(email)
  select a
}
```

Where the database computes no column from the value, as with a function that is not `IMMUTABLE`, make `email_key` a member of the
entity. Every mutation that writes `email` has to write it too.

## Migrations

The `goodb migration` command writes and applies session values and policies:

- `create` writes what narrows: a new table with its policy, a policy added to an entity, or `force: true` gained on an
  existing policy.
- `create` never removes or changes a policy, or takes `force: true` off, by itself. It writes that as a comment for you
  to decide.
- `remove postgres::policy(…)` (other than purely gaining `force: true`) is destructive: `apply` needs
  `--allow-destructive`. Gaining or losing `force: true` emits only `FORCE` / `NO FORCE` without recreating the policy.
- A policy that comes to read the value of another module **with the same setting** is the same policy in the database. `create`
  writes its `remove` and its `add` to run, with a comment that says that they have no SQL. With another setting it is another policy,
  and both lines are a comment for you to decide. Until they run, the table keeps the old policy, and a session that gives the new
  value alone reads no row of it and writes none. A `force: true` that comes with another setting waits with it, and the comment says so.
- A value of another module is written with its module, `common.session.tenant_id`. `create` makes the module of it first, also where that
  has no table: its schema in PostgreSQL is then empty.
- `apply` changes a table and its policy in one transaction, so no other connection sees one without the other.
- `apply` (once it ran), `status` and `baseline` ask PostgreSQL for the policies and `relforcerowsecurity` of the tables
  that the applied migrations give. A table that lacks its policy or its declared `FORCE ROW LEVEL SECURITY` is a warning
  of `apply` and `baseline`, and `Diverged` in `status` (`ORM554`), which then exits with 1 (as does `status --strict`).
  A table with `FORCE` that the schema does not declare is neither touched nor removed, and is reported as a warning remark.
  `mark` looks at nothing. Such a table is refused at the first use of the entity.
  A policy written by hand that reads a column that a migration drops or retypes makes `apply` fail with the error of
  PostgreSQL: Goodb drops policies only by the names of those of the schema.
- The three also name each other permissive policy of such a table, with its roles: PostgreSQL joins them with `OR`.
- The three also warn of a table of an entity or of a collection that has row level security enabled while neither the schema nor the
  database has a policy for it: a role that does not own it reads none of its rows, with no error, and with `FORCE ROW LEVEL SECURITY`
  the owner reads none either. That is what a `DROP POLICY` by hand leaves. `status --strict` exits with 1 then. What to do depends on the table:
  - Its rows are to be kept apart: declare a `postgres::policy(…)` on the entity, or on the one that owns the collection.
  - It is closed on purpose: say so with a policy by hand, `CREATE POLICY closed ON app.note USING (false);`. A table with a policy that
    the schema does not have is not told of here.
  - Every role with a grant may read all of its rows: `ALTER TABLE app.note DISABLE ROW LEVEL SECURITY;`.

  A table whose policy comes with a pending migration is not told of, as `apply` gives it. Neither is an `external entity`.
- `create` makes the policy of a table that is adopted, and does not only say it:
  [taking over a table with row level security](existing-databases.md#taking-over-a-table-that-has-row-level-security).

## SQLite

| The entity has | What happens on SQLite |
| --- | --- |
| `policy` | applying the schema, applying the migration that brings the policy and running a unit over it are refused, with an error that names `postgres::policy` |
| `postgres::policy` | everything runs, **without the isolation** |
| both | refused, as with `policy` |

A project whose `GoodbDatabases` is `Sqlite` alone is told of a `policy` by the build (`ORM696`), where it is written. Such
a project has no isolation by the database: compare the session value in the `where` of each unit.

`session.name` works in units and in `@default`: the value of the session is bound as a parameter, and a session
without values throws. A column has no default of the database for it.

Tests that run on SQLite prove nothing about isolation. Test it on PostgreSQL, with the role of the application, and two
tenants.

## What Is Not Protected

- **The owner of the tables** (unless `force: true` is declared), superusers and roles with `BYPASSRLS`.
- **A role that was granted the role of a `to:` policy**, and a `to:` condition that is wider than meant.
- **Whoever can send SQL as the application's role.** The policy trusts the value that the connection sets: that SQL can
  set any tenant. A SQL injection in your own SQL is a way to every tenant.
- **SQL of your own** (`sql` blocks of migrations, a driver used beside Goodb): a statement that sets no value reads no
  row of a policed table, and one that sets the wrong value reads another tenant's.
- **Foreign keys**: checked without policies.
- **Unique and primary key values**: a conflict tells that a value exists, whoever owns it. A key that a client chooses
  can be probed; generated UUIDs make that useless.
  With `else update … if`, a call that meets a hidden row fails (`42501`) when the condition holds. When it does not,
  earlier minor versions of PostgreSQL (16.15 and 18.6, as measured) give no row, so the condition can be probed too;
  16.16 fails there as well. The row is never changed. Put the tenant in the key to avoid both.
- **Views and functions** that run as their owner (`SECURITY DEFINER`, and views without `security_invoker`) read past
  the policy. `goodb migration status` warns of an `external view` that does.
- **Materialized views** keep the rows that their owner read. A [`@materialized` view](queries.md#views-that-keep-their-rows-materialized)
  over an entity with a policy is refused (`ORM688`), and one over a table that has row level security in the database too (`ORM699`). Use a
  `view`, whose policies hold for who reads. What a **function** reads is not looked for: an `external view` that selects from a function of yours
  is taken, whatever that function reads, also where it is `SECURITY DEFINER` and reads a table with row level security past its policies. A `sql` block that renames a
  materialized view, or moves it to another schema, takes it out of what a migration asks about; `status` then says that it is not
  there (`ORM691`).
- **Timing** and other side channels: a query can take longer because of rows that it does not give.
- **SQLite**, with `postgres::policy`.
