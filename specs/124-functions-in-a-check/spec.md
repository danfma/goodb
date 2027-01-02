# Feature 124: a `check` that calls a function of a text

A `check` could not say that a text has no spaces around it, is in lower case or begins with something, except in SQL. Decided by
the owner in issue #436. It changes FR-023 of [111](../111-pure-functions/spec.md) for a `check`, and leaves it for a policy.

```goql
entity Member {
  id: Uuid @primary
  name: String @check(name == trim(name) && length(name) > 0)
  email: String @check(email == lower(email))
}
```

## What is taken

- **FR-001**: A `check`, in `rules`, on a member or on a scalar, calls `upper`, `lower`, `trim`, `length`, `contains`, `starts_with` and
  `ends_with`, also as `std.name(…)`. Each takes what it takes in a query, and is refused for what it is refused for there. The
  `std::name(…)` that [105](../105-one-syntax/spec.md) removed is told its new form (`ORM105`), in a migration too.
- **FR-002**: Every other call is refused as before, with `ORM374` and a message that says what a `check` takes: a function of the
  database, with `@pure` too, one with a body, and the other functions of the language, but for the durations of
  [126](../126-durations/spec.md), which stand beside an instant. `now()` keeps the `ORM132` that it has, and
  `session.` its own error. A policy and the `where:` of an index take no call, as before.
- **FR-003**: A function of the module with one of these names wins over that of the language, as in a query, so that the `check`
  is refused (`ORM374`). `std.lower(x)` is always that of the language. In a migration, what the module has at that statement decides.
- **FR-004**: What a `check` in quotes says is read in the same way: `@check("length(code) == 3")` is now one.

## What it means

- **FR-010**: The SQL of a call is the one that it has in a query, so that there is one meaning for each function. `trim` takes away
  the same white space, a search compares with the case, and `%` and `_` are letters like any other.
- **FR-011**: **One differs in its text**: `ends_with` on SQLite is a subquery in a query, which SQLite takes in no `CHECK`. There it is
  `substr(text, length(text) - length(sought) + 1) = sought`, which is what that subquery computes.
- **FR-012**: `lower` and `upper` of SQLite change the letters of ASCII alone. It is the `lower` of a query and of an index over
  `lower(email)`, and no third meaning: `É` passes `check(email == lower(email))` on SQLite, and is refused on PostgreSQL. The
  build warns of it (`ORM066`) where it does for a query: not where PostgreSQL holds the check alone. It is told once,
  where the check is written, however many members and files use its scalar or its entity. A replay does not repeat it.
- **FR-013**: A missing value makes the condition unknown, and the row passes, as in every `check`. `??` says otherwise.
- **FR-014**: The build says of no `check` that it is always or never true, and does not begin to.

## Migrations

- **FR-020**: A `.goml` holds the call as it is written. Where the module has a function of the name, in the project or in the
  migrations, `create` writes `std.`, as for an index (105).
- **FR-021**: A check is found in a database by its name, and its condition is not compared (ORM645). So what PostgreSQL gives back
  (`btrim(name, …)`, `(name)::text`) is no difference for `status`, `adopt` and `baseline`.

## What it does not do

- A function of the database that says it never changes (step 2 of the issue), which waits for a case.
- Text put together with `+`, `like`, `? :` and the parts of a date in a `check`.
