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
A condition does not narrow the value: `(p is null ? 0 : p) > 1` is refused, and `(p ?? 0) > 1` is how it is written.

## The shared parts of a key

A missing key is not compared: not by the statement, and not by the C# of the generated method.

## Diagnostics

No new code: `ORM001` (both spellings on one parameter, `null` in a comparison), `ORM065` (a required member, a missing
value compared or searched for) and `ORM333` (`?` on a collection) have the texts.
