# Feature 128: `also` between two queries

`also` makes one list of several queries ([098](../098-combined-queries/spec.md)). It was a part of `from`, so a list that nothing
else is done to needed a query around it, with a name for the row and every member once more. Decided by the owner in issue #454.

```goql
view Agenda {
  from v in Visit select { v.id; v.clinic.id; v.starts }
  also from b in Block select { b.id; b.clinic.id; b.starts }
}
```

It changes FR-001 and FR-002 of 098: where `also` stands. What a list is stays: the members are matched by name, and types, `null`, limits and
what is refused (`ORM686`, `ORM687`) are as they were. A reference is still refused (#332).

## The form

- **FR-001**: `A also B [also C …]` is a query, wherever a query stands: the body of a `view`, a `query` and a `stream query`, and a query
  in parentheses, which is a `let`, a member, or the source of a `from`. It is also what an aggregate reads. Its result is that of
  `from e in (A also B) select e`.
- **FR-002**: What is done to the whole list is done by a query around it: `from e in (A also B) order by e.starts take 20 select e`.
- **FR-003**: A clause is of the query that it is written in, and so is a `let` before its `from`. `order by`, `skip`, `take` and `pick` of
  one query are of that one alone, on both databases.
- **FR-004**: In parentheses, the name that a `let` gave to a query may stand for it: `from e in (payments also refunds)`. A body does not start
  with a name.
- **FR-005**: `also` is no reserved word. It is read as the word after the `select` of a query, or after such a name.
- **FR-006**: Each query of a list has its `select`, in an aggregate too. `into` and a row lock are of no query of a list, as before.

- **FR-014**: In a `view`, an `order by` that no `take` or `pick` keeps is `ORM688` in each query of the list, as in a view of one query.

## What leaves

- **FR-007**: `(…) also (…)`, and names with `also` between them without parentheses around the list, are `ORM105`, which shows the new text.
  One query in parentheses, or one name, is a source as before.
- **FR-008**: The converter moves the parentheses, and nothing else: `from e in (A) also (B)` is `from e in (A also B)`. It does not take the query
  around the list away, so the SQL and the C# of what it converts are the same.

## SQL

- **FR-009**: The body of a `view` or of a query that is a list is the `UNION ALL` itself, with no subquery around it. A query of it with an
  order, a page or `distinct` is a derived table of its own, as in 098.
- **FR-010**: Every other form has the SQL that it had.

## Migrations

- **FR-011**: A `.goml` file may hold either form. One that a database ran is not written again, so the old form is read there for good.
- **FR-012**: A converted view has another text, and `create` writes one `alter view` with it, as for every view whose text changes. Once that
  file is there, `create` has nothing to write. The SQL of a view that the converter changed is the same, so its `alter view` runs nothing: the
  view, what reads it and its grants stay.
- **FR-013**: A view that a person writes in the simple form has other SQL. Its `alter view` makes it again, with the views that read it and
  the grants, as any other `alter view` does.
