# Feature 091: The name of the foreign key of a reference

A database that exists has names of its own, and every constraint but the foreign key of a reference could be given one
with `name:`. Decided by the owner in issue #49.

```goql
student: Student @foreign_key(name: "fk_booking_student") @when_deleted(delete)
room: Room by (tenant_id shared, code) @foreign_key(name: "fk_booking_room")
```

## The annotation

- **FR-001**: `@foreign_key(name: "…")` stands after the type of a to-one reference, or after its `by (…)`, in an `entity`, an
  `abstract entity` or a `trait`. `name:` is its one argument and has to be there (`ORM625`): the columns and the target are
  those of the reference, and `@when_deleted` alone says the delete rule.
- **FR-002**: The name is used as it is written. An empty one, one with a control character, and one of more than 63 bytes, which
  PostgreSQL would cut without a word, are `ORM625`.
- **FR-003**: On a value, a collection or a scalar it is `ORM626`, and in an `external entity`, whose foreign keys Goodb never
  makes, `ORM627`. `@foreign_key(…) -> Target(…)` in front of an entity stays removed (`ORM105`).
- **FR-004**: `ORM032` counts the name: two constraints of one table may not have it. Two tables may.
- **FR-005**: Without the annotation the name is `{table}_{column}_fkey`, as before.

## Migrations

- **FR-006**: `create` writes a name that is given, changed or removed as an `alter` of the member. On PostgreSQL that renames the
  key. SQLite renames no constraint, and to write a table again for a name that nothing there reads is not worth the lock
  and the time: the name is written when the table is next written again, as for a key and a `unique`.
- **FR-007**: A name never says which key of the database is meant. The key is the one over the columns of the reference, in any order, that hold the same columns of its target. A schema
  may give a key the name that the database has for another one, by mistake, and a `DROP` or a `RENAME` that trusted the name
  would take that one. Where there is no such key, a rename fails and changes nothing, and a
  `DROP` has nothing to do. Two references that would be one foreign key twice are `ORM625` if either gives it a name, since
  nothing would tell their keys apart. With neither named, PostgreSQL refuses the second key, and it is `ORM032` where
  PostgreSQL may run (#190); SQLite alone takes the pair.
- **FR-008**: On PostgreSQL, `baseline`, `status` and `apply` say, as a remark, when a key has another name than the one written,
  with the statement that renames it, or, where another key has that name, that the schema is to be corrected. A derived name is not compared: a database that was taken over has other ones, and
  nothing depends on them.

## What was so without it

A migration that changes `@when_deleted` on a database whose key had another name was believed to fail. It did not, on
either database: the key was found by its columns, and was made again under the derived name. What was lost was the name.
