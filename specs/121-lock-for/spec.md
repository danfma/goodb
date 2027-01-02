# Feature 121: a lock says what the row is for

A query had one lock, in the words of PostgreSQL (`for no key update of j`), and every row that it named had the same strength. A
worker that takes a job of a queue needs two: it changes the job, and the owner only has to stay. With `for update of j, o` it
worked on one job of each owner at a time, and `o` needed a `join` only to have a name (#426). It changes
[059](../059-row-locks/spec.md), FR-001 to FR-005.

```goql
query next_job() {
  from j in Job
  where j.ready
  order by j.id
  take 1
  lock j to update skip locked
  lock j.owner to keep skip locked
  select j
}
```

```sql
… FROM "job" "j" INNER JOIN "owner" "owner" ON … LIMIT 1
  FOR NO KEY UPDATE OF "j" SKIP LOCKED FOR KEY SHARE OF "owner" SKIP LOCKED
```

## The clause

```text
lock    := 'lock' row 'to' purpose wait?
row     := name ('.' reference)*
purpose := 'delete' | 'update' | 'read' | 'keep'
wait    := 'skip' 'locked' | 'nowait'
```

| GoodbQL | PostgreSQL | It is the lock that |
| --- | --- | --- |
| `lock j to delete` | `FOR UPDATE` | a `delete` takes, or an `update` of the key |
| `lock j to update` | `FOR NO KEY UPDATE` | an `update` takes |
| `lock j to read` | `FOR SHARE` | keeps the row as it was read |
| `lock j to keep` | `FOR KEY SHARE` | the insert of a row that refers to it takes |

- **FR-001**: The locks stand after `take` and every other clause, and before `select`. Each names one row, and has a wait of its
  own. Only a `lock` or the `select` follows a `lock` (`ORM490`).
- **FR-002**: The row is always named: by the alias of `from` or of a `join`, or by a path of references from one. What a path leads
  to is joined once, also where the query reads it. In a page that is chosen in a block of its own (016 FR-021), what the
  query reads of a row that a path locks comes from that block, so it is read as it was locked.
- **FR-003**: No row is locked twice (`ORM493`), also where one is named by the alias of a `join` and by a path: a `join` on the
  key that a reference holds is the row of that reference, and one on the key of another row of its table is that row. Two
  rows that only the data makes one are not told apart; PostgreSQL takes the stronger lock.
- **FR-004**: A row that may be missing is not locked (`ORM493`): that of a `left join`, and what an optional reference leads to, or
  a path through one.
- **FR-005**: `lock`, `to`, `delete`, `update`, `read` and `keep` are words only in the clause. A member, a parameter and a row may
  have any of these names, as those of 059 FR-002.
- **FR-006**: Locks that follow one another with the same purpose and the same wait are one clause in SQL
  (`FOR UPDATE OF "j", "o"`), which is what the converted form wrote.

## What does not change

- **FR-010**: What needs a transaction, what SQLite refuses, and what cannot lock: 059 FR-006 to FR-015. `ORM491` is told of a view
  that a path leads to, as of one that an alias names. FR-030 changes 059 FR-012 for the `any` and `all` of a `where`.
- **FR-011**: With policies, each row that is locked has to pass those of `select` and `update` (069), one that a path names too.
- **FR-012**: `update … take … skip locked` (088) stays as it is.

## The form of before

- **FR-020**: `for update`, `for no key update`, `for share` and `for key share` are `ORM105`, which writes the new lines with the
  rows and the wait that were written: `for update of j, o skip locked` gives two. Where no lock may stand, in parentheses or in a
  command, it is `ORM492` as before, and a `for` that is none of the four is `ORM490`.
- **FR-021**: `tooling/convert-annotations` writes each as the one with the same lock in SQL: `for update` is `to delete`. Whoever
  only updates the row can then write `to update`, by hand: the tool does not know.

## Rows chosen by other rows (#435)

A queue and a «find and lock» often choose their rows by those of another table. `any` there was `ORM491`, by a rule that is
about the rows that are read: one row of a table no longer answers for an aggregate. In a `where` it is an `EXISTS`, and the
rows of the query stay those of their tables.

- **FR-030**: `any` and `all`, and their `!`, may stand in the `where` of a query that locks, over an entity or a collection,
  one in another. A list parameter is no source of a query (`ORM140`), so it is read by `in` inside them. The SQL is that
  of a query without a lock, and `FOR … OF` names only the rows that have a `lock`.
- **FR-031**: Refused as before (`ORM491`): `count`, `sum`, `average`, `min` and `max`, also inside an `any`; `any` and
  `all` anywhere but a `where`, a `let` that a `where` reads included. PostgreSQL takes `count` and `max` in a query of the
  `WHERE` as it takes `EXISTS`; they stay refused, as the issue asks for `any` and `all` alone.
- **FR-032**: The guide says what the two connections of the tests show: the rows that `any` looks at are not locked, and
  after a wait PostgreSQL reads the row of the query again and not those rows.

## Diagnostics

No new code. `ORM490` is a clause that is not well formed, and `ORM493` a row that cannot be locked.

## Out of scope

Several rows in one line, `UPDATE … FROM`, and a lock on a collection.
