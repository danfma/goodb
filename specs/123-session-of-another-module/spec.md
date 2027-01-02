# Feature 123: the session of another module

A schema of several modules where every table belongs to a tenant declared the tenant again in each module, as a policy read the
`session` of its own module alone, and a trait with the policy could not be shared. Decided by the owner in issue #421.

```goql
module common
session tenant_id: Uuid

trait Tenanted {
  tenant_id: Uuid @default(session.tenant_id)
  rules { postgres::policy(tenant_id == session.tenant_id) }
}
```

```goql
module orders
entity Order extending common.Tenanted { id: Uuid @primary }

query mine() { from o in Order where o.tenant_id == common.session.tenant_id select o }
```

## The name

- **FR-001**: `module.session.name` reads the value that the module declares, wherever `session.name` may be read: a policy, `@default` and
  a unit. Where `session.name` is refused, so is this, with the same error.
- **FR-002**: `session.name` is the value of the module that wrote it, also in a `trait` or an `abstract entity` that an entity of another
  module extends. It is never looked for in another module.
- **FR-003**: Two modules with a value of one name have two values. Each is found by its module and its name together.
- **FR-004**: A name that is not there is `ORM356` at its place. The message says how to write the value of each module that has one of
  that name. What a trait of another file wrote wrong is told there, and not again for each entity.
- **FR-005**: In a unit, a name that is called as the module comes first, as it does for the call of a function: a row, also that of a
  command, the item of a list, a parameter, a `let` and a value of `with`. So a member may be called `session`, and `b.session.title` is a
  path. The expression of an index and of a kept column in a migration starts at a member, and never at a module.

## The values

- **FR-010**: The setting is that of the module that declares it: `common.tenant_id`, or what `@setting` says. A module without a `session`
  has no record.
- **FR-011**: A table needs the values of every module that its policies read, those with `to:` included, and a unit those that it binds. They are checked
  before anything is sent. `PolicedTable.Values` is the record of one module, and `OtherValues` those of the others.
- **FR-012**: What compares the settings of a connection of the application, and what is sent in front of a statement, go by the setting, and
  do not change.

## Migrations

- **FR-020**: A `.goml` file writes the module of a value of another one, `common.session.tenant_id`, in a policy and in a default, so that
  replay alone gives the SQL. `create` writes the module and its `create session`, also where the module has no table.
- **FR-021**: `rename module` changes the name in what reads its values. `drop session`, `alter session` with another type and `drop module`
  are refused while an entity of any module reads one, and `keep module` while a live one does. After `keep module` no entity that is made
  or comes back reads one, until `restore module`.
  An entity that `rename entity a.E to b.E` moves reads the value of `b` where it is declared at that line, as before, and keeps that of `a`
  where it is not, which was an error. A file by hand that declares it in `b` after the move keeps that of `a` too.
- **FR-022**: A policy that reads another value **of the same setting and type**, and is otherwise the same, is the same in the database.
  `create` writes the change to run, with a comment that says so, and it has no SQL. Any other change of a policy waits for a person, as before.
  `force: true` that is gained at once runs, as it does alone, where the setting is the same. With another setting it waits with the rest, and
  the comment says that it is not forced until then.

## What means another thing with the same text

- An entity that extends a trait or an abstract entity of another module read the value of **its own** module, and `ORM356` was told where it had none.
  Where both modules declare the name, it now reads that of the module of the trait. The setting changes with it, unless both have one `@setting`:
  the next `create` shows the policy, and a session without the record of that module is refused before anything is sent.
- A module that has only a `session` is made by `create module`, as one with only functions is: PostgreSQL gets a schema without tables.
- `ORM360` compares two values of two modules by their setting where one is written with its module. Two that are each written as
  `session.name` are compared by their name, as before.
