# Feature 112: an aggregate over a query in the `set` of an update

A mutation could not write into a row what it reads of other rows: an aggregate in `set` was `ORM612`, though the `where` of the same
update takes `any` and `all` ([104](../104-any-in-mutations/spec.md)). Decided by the owner in issue #340, with two errors that say
more, and an example of the guide.

```goql
mutation close_from_entries(id: Uuid) {
  update Case c
  where c.id == id
  set { c.closed_at = max(from e in Entry where e.case.id == c.id select e.recorded_at) }
}
```

```sql
UPDATE "case" AS c SET closed_at = (SELECT max(e.recorded_at) FROM entry e WHERE e.case_id = c.id)
WHERE c.id = $1
```

## What is taken

- **FR-001**: Each of the seven aggregates, over a query that is written in it, in the value of an assignment of the `set` of an `update`:
  alone, in a larger expression, and after `=`, `+=`, `-=` and `??=`. No new syntax.
- **FR-002**: The query is translated by what translates one of a `query` and one of the `where` (104), so it means the same. It may read the
  members of the row that is updated, and what that row refers to. The policies and the session values of what it reads hold.
- **FR-003**: Every query sees the rows as they were before the statement, on both databases, also of the table that is written.
- **FR-004**: A value that may be null, as `max` of no rows, is refused for a required member, as any other value is (`ORM065`).
  `count`, `sum`, `any` and `all` are never null.

## Each form of update

| Form | Takes one |
| --- | --- |
| `update … where … set`, by the key or by any other condition | yes |
| The same with `order by`, `take` and `skip locked` (088) | yes: computed for the rows that were chosen |
| The same in a `with`, in `atomic`, and before or after other commands | yes |
| `update … matched by … { … } else insert …` | no, `ORM612`: it has no `set`, and is one `INSERT` whose new row has nothing to correlate with |
| `insert … else update { … }`, of one row or from a list | no, `ORM612`: for the same reason |
| An update from a list | the language has none |
| The `update` of a migration | no, `ORM612`, as 104 |

## What is refused

- **FR-005**: A collection by its name (`count(b.items)`, `sum(b.items.each.price)`) is `ORM612`, as in the `where`. `count(from i in b.items)`
  is taken.
- **FR-006**: A `when` inside the query, at any depth, is `ORM612`: a filter that is left out would write another value.
- **FR-007**: A key in brackets (`b.stock[…] = 1`) takes none, and neither does an item of a collection that is written (`b.sizes += …`), which
  takes what it took. A query whose source is a collection behind a reference (`from i in b.owner.items`) is refused, as any computed
  value that reads through one (`ORM065`); `from i in Item where i.owner.id == b.owner.id` says the same.
- **FR-008**: An assignment that was not translated leaves no command, also where the reason is told with the schema.
- **FR-011**: A decimal of the caller that `min` or `max` may give back as it is, as in `max(from e in Entry select asked)`, is refused in C# where
  the column would round it (079), also in a branch of `? :` and through a query inside. What is summed is the database's to round.

## SQLite computes the values first

SQLite computes the `SET` of each row after it has written the rows before it. A `sum` over the table that is written would
count what the statement itself had just changed: of two rows of 10 and 20, each set to the sum of both, the second would get 50. An
`UPDATE … FROM` computes the values of every row before it writes one, so a statement with a query in its `SET` is written with
`FROM (SELECT 1)`. It is so whatever the query reads, since a view may read the table too. PostgreSQL needs nothing.

## The errors

- **FR-009**: `x in (from …)` stays `ORM001`. Its message says to write `any(from …)`, or `!any(from …)` for `not in`, with one fixed example of both forms. Where
  no query may be written, it says what it said.
- **FR-010**: A view that a migration has to make again, and that would lose what Goodb does not declare (`security_barrier`, a trigger, a
  default), stops the migration as before. The error says what would be lost and what to do, without the SQL by which Goodb looks for it. Any
  other failure of that statement still shows the SQL.

`security_barrier` itself is not declared: it waits for somebody who depends on it.
