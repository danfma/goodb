# Feature 122: the page after a row, by `after` beside each key

A page by position begins after the last row of the one before, and does not count the rows before it, as `skip` does. With two keys
the position is a pair, which the language could only write with `||`: PostgreSQL then reads the index from its start, and three
comparisons have to agree with the directions of the `order by` (#439). The form is decided by the owner.

```goql
query page(at: DateTime?, last: Uuid?) {
  from m in Member
  order by m.created_at descending after at,
           m.id descending after last
           when at && last
  take 20
  select { m.id }
}
```

```sql
… WHERE ("created_at", "id") < ($1, $2) ORDER BY "created_at" DESC, "id" DESC LIMIT 20
```

## The rules

- **FR-001**: `after <value>` stands after a key and its direction. It means later in this order, so the comparison comes from the
  direction. The values are one position, and not a filter for each key.
- **FR-002**: Every key has its `after`, or none has.
- **FR-003**: The keys tell any two rows apart: they include the primary key or a `unique` whose members are there, of the row and of
  each row that a `join` may repeat it with. A member that the `where` holds to a value counts as a key, as `tenant_id` of
  `unique(tenant_id, number)`. `OneRowProof` (114) answers: rows that tie in every key are one row at most.
- **FR-004**: One `when` at the end of the `order by` holds for the whole position and leaves the order. Without an `after` there is no
  `when`.
- **FR-005**: A key that may be missing is refused, unless a `where` shows that it is there, which `PresentKeys` (#441) says: one of the same
  rows, also before a `take` or a `pick`, that tests or compares the very expression of the key. One that calls a function without
  `@pure` or reads other rows may be another value where it is written again, so a `let` names it.
- **FR-006**: The value is a parameter, or a `let` before the `from`. It is computed once; in a query in parentheses, once for each row
  around. Where the loop around has no place for that (after a `group`, in an `on`, under a `when`, in a branch that may be skipped), the
  value is written where it is read, which is twice where directions differ, where it stands beside two keys, and on SQLite for a first
  key that is a `Decimal` or computed. One that may be missing would give an empty page and say nothing, so a `Type?` parameter needs the
  `when`, and a `let` such as `max(…)` of a query needs a `??`.
- **FR-007**: `after` is a word only there. A member, a parameter and a row may have that name.

## The SQL

- **FR-010**: With one direction it is a comparison of rows; with one key, a plain one.
- **FR-011**: With directions that differ, the first key is bounded and the rest joined by `OR`:
  `a <= $1 AND (a < $1 OR b > $2)`. The index serves the bound.
- **FR-012**: The comparison orders as the `order by` does, since both are of the same expression, type and collation: the column type on
  PostgreSQL, and the stored form on SQLite. A value of a wider type than the key would be compared as that type, where two keys may
  be equal that the order tells apart, so it is refused. So is a reference, whose parts are keys of their own, and a key that calls a
  function of the database without `@pure`.

## Beside other clauses

| With | |
| --- | --- |
| `take`, or no `take` | Taken: the page, or every row after the position |
| `select distinct` | Taken. It selects what orders it already, and so the key |
| A row lock | Taken: the position is a condition of the rows that are locked |
| `pick` before the `order by` | Taken: the position is among the rows that were chosen |
| `pick` after it | Refused: the position would change which rows are the first of each key |
| `group` | Refused: groups have no key that the build knows. The rows are paged in a query that is the source |
| `skip` | Refused: a position takes its place |
| A second `order by` of the same rows | Refused: there is one position |
| `update`, `delete` | Refused (`ORM650`): they have no pages |

## Diagnostics

`ORM712`, at the key, the value or the clause, with what to write. A parameter that may be missing and is not in the `when` is
`ORM061` or `ORM065`, as in a `where`.

## Out of scope

`before` (#457). A `let` that is a whole row, as `after c.created_at`: the language has none
([107](../107-let-before-from/spec.md), [114](../114-one-row/spec.md)). Write `let at = max(from m in Member where m.id == last select
m.created_at) ?? now()`, and the key itself is the parameter.

## What proves it

- Over rows that tie in the first key, the pages joined are the whole list, each row once: in both directions and in mixed ones, for
  each type of key, on both databases.
- `EXPLAIN` on PostgreSQL over many rows, and `EXPLAIN QUERY PLAN` on SQLite, search the index at the position.
