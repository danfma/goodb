# Feature 076: a foreign key without a navigation

A single reference was the only foreign key that Goodb declared, and it needs a column of its own (`ORM353`). A database
that exists has others: a second key over columns that are declared already, a key to a `@unique` of the target, one
that deletes with its target.

```goql
@foreign_key(tenant_id, student_id) -> Student(tenant_id, id)
@foreign_key(room_code, on_delete: "cascade", name: "booking_room_fk") -> Room(code)
@foreign_key(category_id) -> catalog.Category
entity Booking { … }
```

## Rules

- `@foreign_key(columns, on_delete: "…", name: "…") -> Target(columns)` stands in front of an `entity`, an
  `abstract entity` or a `trait`, as many times as needed. An entity that extends the template has it over its own table.
  An `external entity` takes none (`ORM563`); it may be the target.
- The names on each side are read as `@unique` reads them: a value member, `reference.part`, or a reference, which stands
  for all of its columns. Without parentheses the right side is the primary key of the target. A name that gives no
  column is `ORM558`.
- The columns of the two sides are taken in pairs, in the order written: as many on each side, none twice, each pair of
  one type and one column type (044). Otherwise `ORM559`.
- The right side is the primary key of the target or a `@unique` over exactly those columns, in any order. Otherwise
  `ORM560`, which writes the `@unique` to add.
- It is a constraint alone: no member, no navigation, nothing in C#, no change in any query.
- The same columns to the same target as a reference, or the same pairs as another `@foreign_key`, is `ORM562`.
- `on_delete:` is `"cascade"`, `"set_null"` or `"restrict"`; without it the database does what it did (`NO ACTION`).
  `"set_null"` writes `NULL` in every column of the left side, so each has to be optional. There is no `on_update`, and a
  reference takes no `on_delete`. Another value, or a required column with `"set_null"`, is `ORM561`.
- `name:` pins the name; without it `{table}_{columns}_fkey`, with the check of names that collide (`ORM032`).

## Databases

Both, by `EnsureCreated` and by migrations. PostgreSQL adds the key with `ALTER TABLE` once every table is there; SQLite
declares it with its table. Two entities may refer to each other. With a `NULL` in any column of the key nothing is
checked. PostgreSQL makes no index on the left side.

**The check and the action of a foreign key pass over the policies of PostgreSQL.** A key between tables of tenants names
the tenant column, or a row may refer to the row of another tenant, and `cascade` deletes rows that the session does not
see. The count of a `delete` does not have the rows of the cascade.

## Migrations

- `.goml` writes the annotation in front of `create entity`, and `add @foreign_key(…) -> …;` and
  `remove @foreign_key(…) -> …;` in `alter entity`.
- `migration create` writes adding, removing and changing (a `remove` and an `add`); renames of tables, columns and
  `name:` keep the key and rename the constraint.
- A column that is kept keeps the keys that are over it alone, as it keeps its `@unique`s; `restore` gives them back to
  the entity, and `remove constraint "…"` takes one away. A key over a kept member and other columns goes with the
  `keep`, as a `@unique` over them does. A kept entity has no foreign key, and a key to it has to be removed first.
- SQLite rebuilds the table to add, remove or change a key. Rows that refer to nothing are `ORM244` with the query that
  lists them. `baseline` lists the keys that are missing.

## Not in this feature

`on_delete` on a reference, `on_update`, deferrable keys, `match full`, indexes on the left side.
