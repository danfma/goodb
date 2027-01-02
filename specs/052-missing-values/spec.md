# Feature 052: write a missing value from a mutation

No mutation could write NULL to an optional member: `name: Date?` was `ORM001`, `optional` is refused in a mutation
(`ORM062`) and `= null` was `ORM001`.

```goql
mutation end_membership(id: Uuid, last_day: Date?) {
  update Membership m where m.id == id
  set { m.valid_to = last_day }
}

mutation reopen(id: Uuid) {
  update Membership m where m.id == id
  set { m.valid_to = null }
}
```

## `name: Type?`

The value may be missing. The C# parameter is `DateOnly?`, `string?`, `SeatKey?`, …, with no default value: the caller
always says it. It takes a value type and the key of an entity. A `List`, `Set`, `Bag` or `Map` takes no `?` (`ORM333`):
there are no optional collections. It is not `optional name: Type`, which leaves a filter out; writing both is an error.

## `null`

A value only where one is assigned: `insert`, `set`, `overwrite`, the `update` of `on conflict`, a data statement of a
migration. Elsewhere it is an error; a test is written `is null` or `is not null`.

It is also a branch of a `? :` that is itself the value assigned, nested ones included (`set { a.x = c ? y : null }`). Its
type is that of the member and of the other branch; both branches `null` is refused (`ORM065`). Under another operator, or
in a condition, a comparison or a selection, it stays `ORM001`.

## Where a missing value is written

- An optional member or an optional single reference: every column of its own. A shared member (040) is not written.
- A required member or reference: a build error that names it (`ORM065`).
- A `@default` member: the missing value is written, not the default. Only leaving the member out gives the default.
- `+=`, `-=`, `[key] =` and `[null]` take no `null`; an item of a collection of values takes no `Type?` parameter.

## `Type?` in an expression

As an optional member: under `??`, in arithmetic and text, in a selected value, as an argument of a declared function
whose parameter takes a missing value (a nullable result of which may then be missing because of it). It is refused
(`ORM065`) wherever it would be compared or searched for while it may be missing: `==`, `<`, …, `in`, `like`, `Contains`, `StartsWith`, `EndsWith`, a condition of its own, `skip`,
`take`, or the key of an item of a map (`p.titles[key]`, 047). A `??` gives the value back its use, and `p is null` / `p is not null` asks, as of a member.
A condition did not narrow the value here; since #423 it does, as the next section says.

## What a condition has shown (#423)

What a condition has shown to be there is read as there: a parameter on the right of `p is not null && …` and `p is null || …`, and in the value
of a `? :` that the same test leaves it in. Outside of that part it may be missing as before.

### In the `set` and the `returning` of an `update` (#472)

A row that is written passed the `where`, so what that shows is there in the two other parts of the statement.

- **What shows it**: `is not null` at the top of the `where`, or joined there by `&&`, through parentheses. Nothing under an `||` or a `!`, and
  nothing beside a `when`. It is narrower than what a condition shows within itself.
- **A parameter** is there in both parts. Its `is not null` reads no member, and is taken where the `set` reads it and another condition of the
  `where` reads the row. Without that one the statement would write every row, and it stays `ORM071`.
- **A member or a reference of the row** is there in the `set`, whose values read the row as it was. It is there in the `returning` only where the
  `set` writes neither it nor a column that it shares with what is written.
- The C# type of what `returning` gives has then no `?`, and `returning one o.nick` is taken, as its `null` says only that there was no row. `returning o`
  is the entity, as before.
- A bounded `update` and one that a `with` holds follow the rule: PostgreSQL locks the rows that it chose and looks at the condition again.
  `delete`, `matched by` with either `else`, an insert from a list, and the items of `+=` and `-=` over a collection stay as they were.
- The SQL of a statement that was built before does not change, and a `??` over what is shown is still taken. No new code: what is not shown
  is `ORM065`.

## The shared parts of a key

A missing key is not compared: not by the statement, and not by the C# of the generated method.

## Diagnostics

No new code: `ORM001` (both spellings on one parameter, `null` in a comparison), `ORM065` (a required member, a missing
value compared or searched for) and `ORM333` (`?` on a collection) have the texts.
