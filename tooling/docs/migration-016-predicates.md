# Migration Guide — Feature 016 (Predicate Expressions)

Feature 016 is a **breaking (MAJOR)** change to GoodbQL query and mutation units. Generated method names, parameter names and parameter
types do not change, so C# callers keep compiling. The schema of the database does not change either.

## 1. Rewrite your units

| Before | After |
|--------|-------|
| `from User u` | `from u in User` |
| `order by u.name asc` / `desc` | `order by u.name ascending` / `descending` |

`insert`, `update` and `delete` keep `Target alias`. A parameter is still written by its name alone: `where u.email == email`. `@` belongs
to the annotations of the schema.

## 2. Optional filters need `when`

```goql
# Before: omitting name removed the condition.
where u.name == name

# After
where u.name == name when name
```

Conditions joined by `&&` that had their own optional parameter become their own `where`:

```goql
where w.quantity >= min when min
where w.name == name when name
```

The build reports each clause that lacks it (`ORM061`) and shows the line to write. Optional filters now also work through references and
in shaped, composed and `into` results (`ORM040` is gone).

## 3. Other changes that can stop a build

- A required parameter cannot follow an optional one (`ORM063`). The generated method used to move optional parameters to the end; now it
  keeps the order of the unit, so move them yourself and the signature stays the same.
- A mutation takes no `optional` parameter (`ORM062`).
- A parameter cannot be called `cancellationToken`, start with `__` or repeat (`ORM064`).
- Predicates are type-checked (`ORM065`): a `String` member cannot be compared with an `Int` parameter.
- A parameter or a `with` binding cannot share its name with an alias, and a binding cannot be named as a parameter (`ORM064`). A
  parameter cannot be called `true`, `false`, `null` or `not`.
- A comparison of an expression with itself (`ORM070`), a condition of a `where` that reads no member (`ORM071`) and a calculation that
  uses a bare name equal to the member it assigns (`ORM072`) are errors. See
  [Names](../../docs/guides/queries-and-mutations.md#names).
- In `check` constraints, a single `=` and arithmetic are now errors; write `==`. The SQL of every other `check` is unchanged, so no new
  migration is produced.
- A text literal compared with a `DateTime` in a `check` has to be an instant with its offset (`ORM046`).
- The diagnostics of this feature are `ORM060` and up.
- Text literals in units now read the escapes `\"`, `\\`, `\n`, `\r` and `\t`.
- A custom `IParameterWriter` has to implement `WriteList<T>`.

## 4. Behaviour to know

- Comparisons follow SQL with missing values: `x != "a"` does not return rows where `x` is missing.
- `update` and `delete` can now filter through references (`ORM042` is gone).

## New syntax

`||`, `!`, parentheses, `is null`, `is not null`, `in`, `not in`, `List<T>` parameters, repeated `where`, `where … when`, `skip` and
`take`. See [Queries and mutations](../../docs/guides/queries-and-mutations.md).

## NULL in `order by`

On PostgreSQL, a row without a value for a sort key used to come last when ascending and first when descending. It now comes first when
ascending and last when descending, as on SQLite and as with C# `OrderBy`. Pages taken with `skip` and `take` change with it. An index
with the default order no longer serves a sort on an optional member; see [Order](../../docs/guides/queries-and-mutations.md#order).
