# Feature 113: `null` as a branch of `? :`

`null` was a branch of a `? :` only where that was the value assigned (052). In the body of a function, a `let`, a
`select`, a `where` and an `order by` it was `ORM001` (#371).

```goql
function while_open(state: String, deadline: DateTime) { state == "Open" ? deadline : null }

query deadlines() {
  from t in Ticket
  order by t.state == "Open" ? t.deadline : null
  select { t.id; due = while_open(t.state, t.deadline) }
}
```

## The rule

- **FR-001**: A branch of a `? :` may be `null` wherever a value is computed: the body of a function, a `let`, `select`, `where`,
  `order by`, an argument, an operand, and the keys and the members of a `group`. It is one rule, in one place.
- **FR-002**: The other branch gives the type, with its scalar and its type of C#. In nested ones,
  `a ? (b ? x : null) : null`, it is the one value that is written.
- **FR-003**: The result may be missing, as an optional member may: `due` above is a `DateTime?`. What reads it is held to that:
  - a parameter without `?` refuses it (`ORM373`), and so does a declared result without `?` (`ORM702`);
  - a required member refuses it (`ORM065`), and so do the search in a collection and the key of an item
    that is written; an item that is read by a missing key is missing, as with an optional member;
  - a comparison and an arithmetic with it may be missing too, and a `where` leaves out a row whose condition is missing;
  - `??` gives it a value.
- **FR-004**: A branch that is a `Type?` parameter keeps the rule of 052: what may be missing because of a parameter is not
  compared and not searched for (`ORM065`).
- **FR-005**: Two branches that are `null` are `ORM065`, which says what to write: a value in one of them.
- **FR-006**: `set` and `insert` keep what they do, with the same SQL: the member gives a literal its type there, and a required
  member, `+=` and the key of a `matched by` say what they said, also where the `null` is under an operator or in the body of a function. Under an operator of an assigned value the rule is that of FR-001.
  So `a.x = a.x ?? (c ? y : null)` is taken, and `a.x ??= c ? y : null`, which is the same (078).
- **FR-007**: `null` stays refused everywhere else (`ORM001`): alone, under `??`, in a comparison. A `check` and a policy have no
  `? :`.

## The SQL

`CASE WHEN … THEN … ELSE NULL END`. Each parameter goes with its type, and PostgreSQL gives that of the other branch to the `NULL`,
also through a nested `CASE`.

## The result of a function with an optional parameter

Nothing changes: it is optional at every call where the body can be null (103, FR-010). The guide says it, with what to do: a
function whose parameter has no `?`.

## Diagnostics

No new code.
