# Feature 106: extensions, computed members of a type

A rule that is computed from one value, or from one row, is written once and read as a member.

```goql
extension Date {
  quarter: Int { (this.month + 2) / 3 }
}

extension Sale {
  net: Decimal { this.total - (this.discount ?? 0) }
  is_overdue: Bool { this.due < now() && !this.is_paid }
}

query large(least: Decimal) {
  from s in Sale
  where s.net >= least
  select { s.id; s.net; s.day.quarter }
}
```

```sql
SELECT s.id, s.total - COALESCE(s.discount, 0), (CAST(extract(month FROM s.day) AS integer) + 2) / 3
FROM sale s
WHERE s.total - COALESCE(s.discount, 0) >= $1
```

It needs the bodies of [103](../103-functions-in-goodbql/spec.md) and the rules of [105](../105-one-syntax/spec.md).

## The declaration

- **FR-001**: `extension <Type> { … }` stands at the level of a module and holds members: `name: Type { body }`. A body is that
  of 103: any number of `let`, then one expression. The type may be left out, as there. A member takes no parameters: what
  needs one is a function.
- **FR-002**: The type is a value type, a `scalar`, an `entity`, an `abstract entity`, a `trait` or a view, of the module or
  `module.Name`. An extension of a trait or of an abstract entity is of every entity that extends it. One of `String` is of
  the scalars over it too. A collection and a `record` have none.
- **FR-003**: `this` is the value, or the row. A body reads `this`, its `let`s, literals, `now()`, functions, and other
  computed members. It has no `from`, no aggregate and no `session.` (`ORM700`), and a circle is `ORM701`.
- **FR-004**: Of a row, a body reads the members and the parts of the keys that the row itself holds, as a `check` does. It
  does not go through a reference to another row: that is a join that the unit would not show. A row alone is no value, so
  `f(this)` is refused for an entity.
- **FR-005**: There is no form for a function of the database. Its call is written in the body: `{ week_of(this) }`.

## Names

- **FR-010**: An extension serves the whole project, as the names of types do. There is nothing to import.
- **FR-011**: Two members with one name on one type are an error at both places, whether they are of two extensions, of an
  extension and the entity, or of an extension and what the type has by itself (`Date.year`). One that comes by a trait
  counts.
- **FR-012**: By rule 3 of 105, a member of a value type has no name of a function that takes that type alone, of the module
  that declares the extension or of the language. `length` on `String` is refused. `length` as a member of an entity `Room`
  is no conflict.

## Where it is read

- **FR-020**: A computed member is read where 103 lets a function with a body be called, and is refused where 103 refuses it,
  as in a `check`, a policy and a data statement of a migration. An index is the exception, below.
- **FR-021**: `s.net` alone in a `select` or in a shape is a field called `net`. Through a reference, `s.customer.full_name`
  makes the join that `s.customer.name` makes.
- **FR-022**: It is not stored. It is no column, `select s` does not bring it, the C# type of the entity does not have it, and
  a `set` or an `insert` that writes it is refused with that reason.
- **FR-023**: Where what it is read of is missing, it is missing: `s.day?.quarter` of a sale with no day. Where the body would
  give a value for a missing one, as `length(this) > 0 ? "yes" : "no"`, the build guards it. Where it would not, nothing is
  added.
- **FR-024**: A value that the body reads twice follows FR-012 of 103.

## Written in place, and no word to choose

`{ }` is always written in place of the read, and `= postgres::"…"` is always a function of the database. So there is no
`inline`. PostgreSQL can read a function of a row as a column too, `s.net` for `net(sale)`. It was tried on PostgreSQL 17:

| | Written in place | Function of the row in the database |
| --- | --- | --- |
| Without an index | The expression | In `sql`, the same plan. In `plpgsql`, a count of 200,000 rows took 173 ms and not 4 ms |
| With an index over it | Serves | Serves, when the function is `IMMUTABLE` |
| The body changes | The index is another one, and the old one is no longer used | **The index stays with the old results.** A filter found row 1001, and without the index row 500 |
| A column that it reads is renamed | The SQL follows | The next `insert` failed inside the function |
| Where it lives | In the schema | In the schema and in every database, with its own migrations |
| SQLite | Works | Has none |

## Indexes

A body that computes from the row alone gives the same each time, so it can be indexed:

```goql
entity Sale {
  id: Int @primary
  total: Decimal
  discount: Decimal?

  rules {
    index(net)
  }
}
```

```sql
CREATE INDEX "sale_net_idx" ON "shop"."sale" (("total" - COALESCE("discount", 0)));
```

- **FR-030**: `index(…)`, `postgres::index(…)` and `unique(…)` take a computed member of the entity beside its members, with
  `asc`, `desc` and `where:`. A `unique` with one is a unique index and no constraint, as in FR-004 of 101.
- **FR-031**: The body has to give the same each time. One that reads `now()`, here or in what it calls, is refused. One that
  calls a function of the database relies on what that function is, as in FR-007 of 101.
- **FR-032**: **A literal of a body is written in the SQL, never sent as a parameter**, in the index and in every unit. Sent
  as `(month + $1) / $2`, the expression is another one for the database: with a generic plan, PostgreSQL 17 did not use the
  index, and with the literals written it did.
- **FR-033**: A migration holds the expression and not the name of the member, since it is replayed after the body changed:

  ```goml
  alter entity Sale {
    add index((total - (discount ?? 0)), name: "sale_net_idx")
  }
  ```

  An expression stands in parentheses there. It is a form of `.goml` alone: a schema names a member.
- **FR-034**: When a body changes, `create` writes the removal and the new index of each index that reads it, directly or
  through other members. `status` and `adopt` compare the expression as they compare the `where:` of a partial index.

## Editors

After `.` completion offers the computed members with their types, marked as computed. Hover shows the body, and definition and
references work as for a function. `extension` and `this` are words in their places only: a member may be called either.

## What proves it

- **SC-001**: Each member of the tests gives the same as its body written by hand in the unit, on both databases, for a row
  and for a value that is missing.
- **SC-002**: On PostgreSQL, a unit that filters by `net` uses the index over it, under a generic plan as well.
- **SC-003**: After a change of the body and its migration, the rows found with the index are those found without it.

## The order

1. Extensions of value types and scalars.
2. Extensions of entities, traits and views.
3. Indexes over them, with the migrations.

Each is a pull request that stands alone. FR-032 enters with the first.
