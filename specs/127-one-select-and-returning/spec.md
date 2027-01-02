# Feature 127: `select` and `returning` take the same

`returning` gives the row that a mutation wrote, and `select` the row that a query read, but each took what the other refused: a
`returning` no name and no computed value, a `select` no value alone. Decided by the owner in issues #462 and #447. It builds on #418,
which already plans the references of a `returning` as a `select` does.

```goql
mutation close(id: Int) {
  update Order o where o.id == id set { o.total = 1 }
  returning one { o.shop.id; order_id = o.id; double = o.total * 2 }
}

query names() { from c in Customer order by c.name select c.name }
```

## `returning`

- **FR-001**: The list `{ … }` and a value alone take what a `select` takes, as long as it comes from the written row: a name with `=`, a
  computed value, a computed member, a function of the language or of the database. Names, types and what may be null are those of a
  `select` of the same.
- **FR-002**: The values are of the row after the write. Of a `delete` they are of the row that it deleted.
- **FR-003**: What needs another row is refused: a member beyond a reference, an aggregate, a query in parentheses, a collection. The
  error is `ORM065`, or the one that the construct has, and says to read it in a query.
- **FR-004**: A value in a list has a name, unless it is a path. `returning n = o.id` without braces, and `returning o { … }`, stay
  refused, with the list in the message.
- **FR-005**: It is the same with `one`, in a `with`, with `order by row`, after `matched by … else`, and in every statement of a
  mutation. A `with` still holds one value, so a list there stays `ORM045`. In a plain `insert … else keep` (and
  `else update … if … else keep`), two statements compute `returning`, so a function of the database without `@pure` there is `ORM703`.
- **FR-006**: `ORM150` and `ORM093` are told of a computed value that may be missing as of an optional member.
- **FR-007**: A parameter or a `session` value in it is bound after the values of the statement. The name of a `with` is no value there.

## `select`

- **FR-008**: `select` takes a value alone: any that a member of a record can be. The result is that value with no record around it, also
  after `one`, `distinct` and `group`, and in a `stream query`.
- **FR-009**: The SQL is that of `select { … }` with the same value. Only the type in C# changes.
- **FR-010**: `select one` of a value that may be missing is `ORM150`, which shows the list.
- **FR-011**: A view is a set of named columns, and takes no value alone. `into` builds a record, and takes none either.

## Both

- **FR-012**: A parameter alone that has the name of a member of the row, as `returning name`, is `ORM072`: it is more likely the member
  without its alias. In a list it has a name of its own, as `name = name`. After a `group` the members are out of reach, and it is taken.

## How

- A list of plain members, and a plain member alone, go the way that they went, so no SQL and no C# that builds today changes.
- Everything else is the plan of a `select`, by `ReturnedMembers`. A `RETURNING` list is now of expressions, and not of columns alone.

## What it does not do

- There is no query at the end of a mutation (#448), and no message promises one.
- Shapes stay as they are (#463).
