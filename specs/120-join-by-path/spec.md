# Feature 120: a `join` follows a reference or a collection

A `join` had to say again how two entities are joined, when the reference already says it: the entity and the key were written a second
time, a wrong key was built, and the table was joined twice where the reference was followed too. Decided by the owner in issue #459.

```goql
from j in Job
join o in j.owner
```

```goql
from o in Order
left join l in o.lines on l.quantity > 1
```

```sql
FROM "job" "j" INNER JOIN "owner" "o" ON "j"."owner_id" = "o"."id"
FROM "order" "o" LEFT JOIN "order_line" "l" ON "l"."order_id" = "o"."id" AND "l"."quantity" > 1
```

## What is taken

- **FR-001**: After `in`, a path that begins at a row that is read before the `join`: that of `from`, of an earlier `join`, or of a query
  around this one. It may go through references (`j.owner.company`), and ends in a reference or in a collection of entities.
- **FR-002**: `on` may be left out. Where it is written, it is what the relation does not say, and need not name the new row.
- **FR-003**: The relation is joined whole: every column of a composite key, the shared ones too, and the key that `by (…)` names.
- **FR-004**: `join` leaves out the rows without the other one: of an optional reference, and of an empty collection. `left join` keeps
  them, and what it joins is read with `?.`, as of any `left join`.
- **FR-005**: The path is written with `.` alone, also where it begins at the row of a `left join` or goes through an optional reference. It
  reads no value: where there is no row on the way, the `join` finds none.
- **FR-006**: For `select one` (114), a `join` of a reference meets one row at most and one of a collection may meet several. The proof
  reads it in the condition, as it reads any other.
- **FR-007**: A `join` of an entity needs its `on`, as before.

## One row, one `JOIN`

- **FR-008**: After `join o in j.owner`, `j.owner` is `o`: a member, a shape, a collection or a longer path that goes through it reads the
  row that is joined, and joins nothing more.
- **FR-009**: It is so where both always give the same: after a `join`, with an `on` or without, since a row that it leaves out is not in
  the result; and after a `left join` without `on`, of a reference that is followed by a `LEFT JOIN` anyway (an optional one, or one
  after something optional).
- **FR-010**: Everywhere else the table is joined twice. After a `left join` with an `on`, `o` may be missing where the owner is there. After a
  `left join` of a required reference, `j.owner.name` is never null in C#, and a policy that hides the owner would make it so. What was
  read before the `join`, as in a `where` in front of it, has its own `JOIN` too, and so has what a group reads of its rows.
- **FR-011**: The nullability in C# is that of the path, whatever was joined: `j.backup.name` is optional after `join b in j.backup`, and
  `b.name` is not. So is the `JOIN` of what comes after it: `j.backup.company` is a `LEFT JOIN` and `b.company` an `INNER JOIN`, each with its own alias.
  Where a policy hides the company, `j.backup.company.name` is null and the row stays, as without the `join`.

## What is refused

- **FR-012**: `ORM140`: a path that begins at a `let`, a group or a parameter (a `let` is #445), one written with `?.`, a collection of
  values, a collection with `table:`, a collection in the middle of a path, and a member that is a value. A member that is not there is
  `ORM011`.
- **FR-013**: `ORM711`: an `on` that says a relation again, whichever side is written first, with the path in the message. Where the `on` says more, the
  message keeps the rest: `left join l in o.lines on l.quantity > 1`.
- **FR-014**: It is the error only where the path says the very same: each column of the key is compared with `==`, joined by `&&`, and one
  path alone says it. A key that is compared in part is no error, nor is a condition that two references or two collections would say, a
  comparison under `||`, or a reference back to an entity that declares no collection of it.
- **FR-015**: A view in a `.goml` file keeps the `on` that it has. A file that a database ran cannot be written again, and its SQL is right.

## The SQL

- **FR-016**: The reference is on the left of `=`, as where a path is followed, and the element of a collection is. A hand-written
  `on o.id == j.owner.id` gave the two sides the other way round. Nothing else of a converted query changes, save for a `JOIN` that is no
  longer made twice. Parentheses around the whole `on` go with the relation that they held. A view that is converted has another text, so `migration create` writes an `alter view` for it.

## Conversion

- **FR-017**: `convert-annotations --join-paths <files>` writes the path, with the entities of the project. It is a mode of its own, as it needs the
  whole schema. What it cannot tell stays, and `ORM711` says what to write.

## Left out

- A `let` as the source of a `join` (#445), and a second `from`: it has no place for `left`, and two without a relation multiply the rows.
- `l.order` after `join l in o.lines` is joined on its own, as it was.
