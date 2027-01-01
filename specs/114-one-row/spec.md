# Feature 114: one row at most, `select one` and `returning one`

A query by a key gave a list that never had more than one row, and the caller took it apart. A write had the opposite fault:
`update … where … returning u` gave one row when several changed, the first that the database sent, and nothing said so (#403).

```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}

mutation rename(id: Uuid, name: String) {
  update User u where u.id == id
  set { u.name = name }
  returning one u
}
```

Both give `ValueTask<User?>`. `one` means **at most one**, and the build proves it.

## The rules

- **FR-001**: Without `one` a list, with `one` the row or `null`: for a query, and for the `returning` of an `update` and of a
  `delete`. So `returning u` without it gives every row that changed, where it gave the first. This is a break.
- **FR-002**: The build proves it, and nothing fails at run time. Without a proof it is `ORM707` at the `one`, which says what to
  write: `@unique` on the member, `order by … take 1`, or no `one`.
- **FR-003**: The result is never inferred without the word. A `@unique` that is added in another file would change a list into an
  object, and with it the JSON that somebody else reads, with no line of the query changed.
- **FR-004**: It is written only where there is a choice. An `insert`, an `update … matched by`, a query without `from`, a
  `stream query`, a `view`, and a query whose rows something else reads refuse it (`ORM708`).
- **FR-005**: `select one u.member` gives the value of a member of the row. Of an optional member it is `ORM150`, as
  `returning one u.member` is: `null` would not say which is missing. `select one { u.member }` does.
- **FR-006**: A `with` holds one value, so an `update` or a `delete` there needs `returning one`, or no `returning`, which is the
  count.
- **FR-007**: The SQL is the one that the same query has without the word.
- **FR-008**: `one` is a word only after `select` and `returning`, where the row, a member list or a member follows. A row, a
  parameter or a `let` named `one` that `select one` would also mean is `ORM709`. The name is free everywhere else.

- **FR-009**: A query in parentheses in a `select` takes it too, and gives an object or a value that may be missing in place of a list:
  `last = (from o in c.orders order by o.day descending take 1 select one { o.id; o.total })`. The values of the row around are values of
  another row, so `o.customer.id == c.id && o.day == day` proves it by `unique(customer, day)`. A `let`, an aggregate and a source read
  rows, and not one value, and refuse it as FR-004 says.
- **FR-010**: The converter writes the word, by a mode of its own (`--one-row`): a `returning` without it is still right, and means every
  row, so the mode is for files of before and runs once. Where nothing proves the row, `ORM707` tells the author.

## The proof

One component, `OneRowProof`, answers for queries and for writes. It reads the conditions as they were translated, so that what a
key is has one list: that of the primary key and of the `unique`s that `matched by` and the indexes of the tables use.

There is one row at most where

- a `take 1` is written as a number and always applies, and what follows it does not repeat its row; or
- every column of a key of the row is equal to a value that is not of the same row. A key is the primary key, a `unique`, a
  `unique(…, where: …)` whose condition the query has too, or a `unique` over a call or a computed member that the condition
  writes as the same expression. The value may be a parameter, a literal, one of the session, or what a `let` gave. With
  `distinct_nulls: false`, `== null` fixes a member as a value does. And every `join` is held to one row in the same way.

A reference to the row of a key counts by all its parts: `b.author == author`, and `b.author.id == id`.

What is no proof: a condition under `when` or `||`, an `in`, a `take` of a parameter or with `when`, a key compared with a member
of the same row, a value that a function of the database without `@pure` gives, which may be another for each row, a `unique` that
only one of two databases has, a `join` that may meet several rows. The rows of a `group`, of `from e in (…)`, with `also` or
without, and of a `view` have no key: only `take 1` proves them. What is in doubt is no proof.

## The writes

The rows of an `update` or a `delete` without `one` are read whole, in the batch of their run, and given as an
`IReadOnlyList<T>`. An `update … take n` gives a list as before, and `take 1` with `returning one` the row.

## Left out

- A method that gives exactly one row or throws: `?? throw` is one line of C#, with the exception of the application.
- `select distinct one`: one row is distinct already.
