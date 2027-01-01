# Feature 116: a computed member that the database keeps

A computed member (106) is written out wherever it is read. An index over it is an index over an expression, and under a
policy PostgreSQL does not search such an index by it: `COALESCE` and most functions are not `LEAKPROOF`, so the policy
is asked first, of every row of the tenant. A column has no such limit. `@stored` makes the member a column that the
database computes and keeps.

```goql
extension Payment {
  moment @stored { this.paid_at ?? this.created_at }
}
```

```sql
"moment" timestamp with time zone GENERATED ALWAYS AS (COALESCE("paid_at", "created_at")) STORED NOT NULL
```

It is the same member. The annotation says how the database has it, and nothing of what it is: to write it or to take it
away changes the result of no unit, and the text of none.

## The language

- **FR-001**: `@stored` stands after the name of a member of an `extension`, or after its type: `name @stored { … }` and
  `name: Type @stored { … }`. It takes no argument. `@column("…")` beside it gives the column its name, as it does for a
  member of an entity; without it the column has the name of the member under the convention.
- **FR-002**: The member is of an entity, an abstract entity or a trait. Every table that gets the column is of the module
  that writes the extension, since a migration of that module adds it. Over a view, a `record`, a value type or an
  external entity it is refused, and so where an entity of another module extends what is extended.
- **FR-003**: The body takes what an `index` over a computed member takes, by the same rules (106 FR-030): no `now()`, no
  session, no other row, no time zone, no text made of a value. What one of the databases of the project cannot keep is
  refused, with an error that names the database.
- **FR-004**: The type of the column is that of the member, and it is `NOT NULL` where the member always has a value.

## What reads it

- **FR-010**: One place decides what a read of the member is: its column where it is kept, and its body where it is not.
  `select`, `where`, `order by`, `index`, `unique` and `include:` read the column. `include:` takes a kept member, and
  still refuses one that is not.
- **FR-011**: Nobody writes it: no insert, update, upsert or `copy` names it. `select p` does not bring it, and the C# type
  of the entity does not have it.
- **FR-012**: The body of a kept member may read another kept member. In the expression of the column that one is written
  out, since PostgreSQL takes no generated column in the expression of another.
- **FR-013**: A `check` and a policy take no computed member, kept or not, as before.
- **FR-014**: `matched by` names no kept member, as it names no computed one.

## Migrations

```goml
alter entity Payment {
  add moment: DateTime @stored(paid_at ?? created_at)
}
```

- **FR-020**: A migration writes the member with its type and its expression, as it writes an index over one (106 FR-033):
  the body may be another by the time the file is replayed. The form is that of a member, in `create entity` and after
  `add`, with `@column` where the name is given. It takes no `= value`: the rows that exist have the value at once.
- **FR-021**: `drop name` removes the column, and loses nothing. `rename a to b` renames it, and the expression of one
  that reads a renamed member follows.
- **FR-022**: Another expression, or another type, is the column made again: `alter name: Type @stored(…)`. PostgreSQL 16
  has no way to change the expression, and SQLite none at all. `migration create` writes above it that the table is
  written again, and is locked while it is.
- **FR-023**: `@stored` put on a member is `add`, and taken off is `drop`. An index over the member is over an expression
  before and over a column after, so it is removed and added with it.
- **FR-024**: A member that the expression reads is changed of type, or dropped, only without the column. A change of
  type makes the kept column again around it; a drop is refused while the expression reads the member.
- **FR-025**: `adopt` takes a column that a database has already: `adopt name: Type @stored(…)`. It is held to the
  expression, as an adopted index is, and a column that is not kept (`VIRTUAL`), or that is no computed one, is refused.
  `status` and `baseline` compare the expression in the same way.
- **FR-026**: SQLite adds no kept column to a table that is there, so the table is made again, as it is for other changes.
  Nothing is dropped with `CASCADE`.

## Errors

| Code | When |
| --- | --- |
| `ORM710` | `@stored` where no table of the module has the column, or over a body that no column keeps |
| `ORM508` | `include:` of a computed member that is not kept |
| `ORM371` | A kept member with the name of a member |

## What proves it

- **SC-001**: The units of a schema give the same results with and without `@stored`, on both databases.
- **SC-002**: Under a policy, for a role that it holds, a search by `index(tenant_id, moment)` reads by both with
  `@stored`, and by the tenant alone without it.
- **SC-003**: Every change of FR-020 to FR-026 is applied to rows that exist, on PostgreSQL 16 and on SQLite, and `status`
  finds nothing to do after it.

## Out of scope

- A computed column that is not kept (`VIRTUAL`).
- A kept member in a `check`, a policy, a key, `no_overlap` or a reference.
