# Feature 102: Filters that are left out, wherever a filter is

A filter with `when` leaves the command when its parameter is missing (016). It could not do so inside parentheses, and
nothing joined two of them by "or". Decided by the owner in issues #253 and #254.

```goql
query search(tenant: Uuid, name: String? = null, code: String? = null, since: Date? = null) {
  from p in Product
  where p.tenant.id == tenant
  where p.name == name when name
  or where p.code == code when code
  where any(from s in p.sales where s.day >= since when since)
  select p
}
```

| `name`, `code` | SQL of the group |
| --- | --- |
| both | `AND (name = $2 OR code = $3)` |
| one | `AND name = $2` |
| none | nothing |

## `when` in every query in parentheses

- **FR-001**: `where`, `skip` and `take` take a `when` in every query in parentheses of a `query`: in `any`, `all`, `count` and the
  other aggregates, over a group too, in a `let`, in a condition, and in a collection that is selected.
- **FR-002**: `when` covers the clause that it ends, and no more. A clause that is off leaves the query around it as it is. One
  inside a clause that is itself off goes with it.
- **FR-003**: Each clause names in its own `when` the parameters that it needs (`ORM061`). What holds the parentheses is asked for
  those of the rest of the query: its `select`, `let`, `order by`. The `when` of a clause around counts for all that it holds.
- **FR-004**: An aggregate over a group whose filters are all off has no `FILTER`.
- **FR-005**: `when` in a mutation stays refused, inside parentheses too.

## `or where`

- **FR-006**: `or where` joins the `where` right above it, and those that follow it, into one group. A new `where` begins another.
  Groups are joined by "and", so an `or where` never widens a filter of another group, the condition of a `join`, nor a policy.
- **FR-007**: It is written after a `where`, with nothing but `where` clauses between. Anywhere else it is `ORM001`.
- **FR-008**: `when` covers the whole clause that it ends, whatever `&&` and `||` it has. Such a clause keeps parentheses of its own.
- **FR-009**: A clause of the group without a `when` always applies, beside those that do.
- **FR-010**: A group is in parentheses when more than one of its clauses is on. One whose clauses are all off is no condition: it is
  neither `TRUE` nor `FALSE`.
- **FR-011**: A group in which no clause has a `when` is `ORM698`, which shows `||`.
- **FR-012**: `or` is a word only before `where`. It can still name a parameter.
- **FR-013**: In an `update` or a `delete` it is `ORM001`, which says that no filter is left out there.

## SQL

- **FR-014**: The text is made of pieces fixed at build time. A piece asks for all of its parameters, or for some number of the
  clauses of a group: one, for what stands before the group, and two, for its parentheses. Nothing grows with the
  combinations of what is on.
- **FR-015**: A value is numbered where its piece is appended, so what is off takes no number, in the query around it too.

## Out

- `and where`, since a `where` says it, and `not where`, since `where !(…) when x` does.
- `when` on `pick`, `join`, `order by` and `let`.
