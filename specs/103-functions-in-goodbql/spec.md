# Feature 103: functions written in GoodbQL

A `function` named one that the database has (042). With `{ }` it is written here (#31), and the build writes its body in
the SQL of each call.

```goql
function net(total: Decimal, discount: Decimal?) {
  total - (discount ?? 0)
}

function net_with_tax(total: Decimal, discount: Decimal?, rate: Decimal): Decimal {
  let base = net(total, discount)
  base + base * rate
}
```

`select { o.id; net = net(o.total, o.discount) }` is `SELECT o.id, o.total - COALESCE(o.discount, 0) AS net`.

## The declaration

- **FR-001**: After the parameters, `=` names a function of the database and `{ }` holds a body: any number of `let`, then
  one expression, which is the result. There is no `return`. Each ends as an item does (090).
- **FR-002**: The type of the result may be left out before `{ }`, and is then that of the expression. When it is written,
  the expression has to be of that type, and may lack a value only where the type has `?` (`ORM702`). Before `=` a
  function without a type gives nothing ([110](../110-functions-without-result/spec.md)).
- **FR-003**: A body reads its parameters, its `let`s, literals, `now()` and other functions, of the database or
  written. It has no `from`, no aggregate and no value of `session.` (`ORM700`).
- **FR-004**: A parameter is one value. A collection, and `@postgres::column_type` on a parameter or on the result, are of
  functions of the database alone (`ORM370`): nothing is sent to one that is written here.
- **FR-005**: A function that calls itself, directly or through others, is `ORM701`, with the path. It is told once for a
  circle, and what calls a function that was refused says nothing more.
- **FR-006**: An error inside a body is told once, in the body, whether something calls it or not. An error of a call, as a
  wrong argument, is told at the call.
- **FR-007**: Names follow the rules of functions of the database: one namespace for both (`ORM371`), found in the module
  of what is being read, and `module.name(…)` for another one. A body finds the names of the module that declares it. A
  parameter or a `let` has no name of a function, of another parameter or of another `let` of the body.

## The call

- **FR-010**: The arguments are held to the parameters as those of a function of the database are (`ORM373`): how many,
  their types, and no value that can be missing for a parameter without `?`. Inside the body, an argument has the type of
  its parameter, so a body means the same at every call.
- **FR-011**: The body is written in the place of the call, on both databases, with parentheses where what is around it or
  inside it would bind in another way. A null argument is a null inside.
- **FR-012**: An argument that the body reads more than once gives the same in each place. One that gives the same each time
  it is computed (members, parameters, literals, and what is computed from them) is written in each. One that calls a
  function of the database or reads rows may give another value the next time, so it is computed once:
  - by a name: `let id = new_id()` before `f(id)` is held once, since a `let` counts how many times the body reads it;
  - where the call stands in a clause of a query, or in its result, and is always computed, by a `let` that the build adds;
  - anywhere else it is refused (`ORM703`): in a mutation, in a query in parentheses or an aggregate, after a `group`, in
    the `on` of a `join`, in a key of a `group` or of a `pick`, after a page (`skip`, `take`) that ends a stage, in a
    clause with `when`, and in a part that may be skipped (`? :`, `??`, `&&`, `||`), where computing it before would run
    what the query says not to run.
  A `let` of the body is held to the same rule.

  Computed once is once for each row, on both databases: what names nothing of the row is tied to what tells the rows apart,
  which is the key of the source and of each row that is joined, all the members and references where there is no key, or the keys of the
  `group` before the page. One column is not enough on PostgreSQL, whose plan may keep what a costly function gave for a value
  that it saw before. This holds for every `let` of a query that is read twice or more and calls a function of the database,
  whether a function with a body is called or not. What calls none is the same for every row, and is not tied. Two things
  are as they were before: a value that names a member is tied to nothing else, and a `let` after a `group` with no page is
  written where it is read.

  A `let` that is read once is written where it is read, in every query, as it was before this feature. A read in an
  aggregate, in a query in parentheses, or in the `order by` before a `skip`, `take` or `pick` counts as two. One that is
  read once may be computed again, or give the same, for another outer row: nobody can read two values of it. So a
  function that gives a new value each time may give the same one for several outer rows, or another one, and an index
  over the function serves the condition that reads it.

  A `let` that is read twice or more is computed once for each row, before any `? :`, `??`, `&&` or `||` that reads it is
  judged: a call that can fail belongs inside the branch and not in the `let`. In an inner query, only one that names no
  row, as `new_id()` or `lower("X")`, is once for each row of every loop around it, not of its own alone: it is tied to
  what tells the rows of each of them apart as well. One that names a row, of its own query or of one around it, is tied
  to nothing more, so that the database may compute once what reads none of the rows around: a function that gives a new
  value each time may then give the same one for several outer rows. After a `group` that no page follows there is no
  place to tie a value: it is written where it is read, as before, and may be the same for several rows around. That is no
  error, since the function may always give the same, as `lower` does, and Goodb cannot know. `ORM703` is only for the
  arguments of these functions.
- **FR-013**: An argument that no part of the body reads is checked and not written, so what it would do is not done. Nor
  is a `let` that only such arguments name. What it calls counts as called, as what an unused `let` calls does (FR-015).
  It is checked as one that is read more than once, whatever the statement reads: a `let` that it names stands for a value
  that is held already, wherever that `let` can be, and a call inside it whose own argument has no place to be computed once is
  `ORM703`, as in `o.count > 1 && first_of(o.count, pair(new_id())) > 1`. One that a body gives to another function is
  checked once, with the body, and not at each call.
- **FR-014**: What a call becomes has at most 512 levels and 4096 parts, and functions call one another at most 32 deep
  (`ORM704`): functions that call others twice double at each step.
- **FR-015**: A unit that calls one does not run on a database where a function that the body calls has no name, as if it
  called that function itself. That holds for a call in an argument that is not read and in a `let` that nothing reads.

## Where it is called

| Place | Called | Why |
| --- | --- | --- |
| `where`, `on` of a `join` | yes | An expression of the statement. An index over what the body reads still serves |
| `select`, a computed member of a shape | yes | The same |
| `order by`, the key of a `group`, the key of a `pick` | yes | The same |
| `let` of a query | yes | The same, computed once where it is read twice |
| An aggregate and a query in parentheses | yes | The same; an argument is not held there (FR-012) |
| The value of a `set` or of an insert, the `where` of a mutation, a `with` | yes, where one of the database is | The same; an argument is not held there |
| A `view` (099) | no (`ORM374`), nor in the argument of another call | A view is kept in migrations as it is written, and is replayed with no body of a function. A body that changes would change the view with no migration that says so. The expression is written in the view, or the function is called in the query that reads it |
| `check` | no (`ORM374`) | A check is kept in migrations and compared with the database. A body that changes would change the rows that a table takes with no migration that says so, and a check computes by rules of its own |
| `policy`, `postgres::policy` | no (`ORM374`) | The same, and it isolates rows |
| `index`, `unique`, `where:` of one | no (`ORM508`, `ORM374`) | An index has members and calls of the database (101), and no expression |
| `@default` | no (`ORM156`) | Rule 6 of the issue: it keeps to functions of the database |
| The data statements of a migration | no | A migration is replayed as it was written, and a body would change under it |

Migrations keep nothing of these functions: a `.goml` has no `create function` with a body, and a change of one plans
nothing.

## Editors

The type of the result that was found is in hover and in the detail of a completion. A body that is still being typed
takes no other declaration of the file with it, and completion works inside it, over the parameters and the `let`s.

## Later

Functions of C# that run inside PostgreSQL, and a body that reads rows.
