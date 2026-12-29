# Feature 040: references to an entity with a composite key

`@primary(a, b)` exists, but nothing could refer to such an entity (`ORM165`), it had no collection and no identity, and
`GetAsync` took one value. A reference to it is now written as any other, and no syntax is added.

```goql
module booking;

@primary(row, column)
entity Seat {
    row: Int;
    column: Int;
    label: String;
    tickets: Set<Ticket>;
}

entity Ticket {
    id: Uuid @primary;
    seat: Seat;        // seat_row, seat_column
    upgrade: Seat?;    // upgrade_row, upgrade_column, both null or both set
}
```

## Columns

- One column for each part of the key of the target, in the order of the key, of the type of the part, named after the
  reference and the part by the naming convention: `seat_row`, `seat_column`. The name comes from the member of the
  part, not from its `@column`.
- A part that is a reference gives the columns of that reference, all the way down: to an entity with a composite key
  `flight_seat_row`, to one with a key of one member `flight_plane_id`.
- One foreign key over all of them, `{table}_{column}_{column}_fkey`, to the columns of the key of the target.
- `?` makes every column optional, and the check `{table}_{column}_{column}_check` keeps them all null or all set.
- Which column holds which part is a list of pairs everywhere, never "one reference, one column".
- A reference to an entity with a key of one member is as it was: `<ref>_id`, and the same SQL, C#, snapshot and hashes.

## Where a reference is used

| Form | What it does |
| --- | --- |
| `t.seat = s` | writes every column; `s` is a parameter or a `with` binding that holds a key of `Seat` |
| `t.seat == s`, `t.seat != u.seat` | compares every column: equal when all are, different when any is |
| `t.seat is null`, `is not null` | as for any optional member |
| `t.seat.row` | read from the row itself, without a join |
| `t.seat.label` | one join, on every column |
| shapes, `[left] join`, `let`, `order by` (in the order of the key) | as for any reference |
| `with`, `upsert`, `@unique(seat, day)`, `@primary(seat, day)` | every column |
| `owner:`, `index:`, `order:`, `key:` | a composite owner or element: every column; `order:` and `key:` name value members, as before |
| `overwrite` | as before, over `@generated` and `@concurrency` members, which no reference and no part of a key can be; the insert writes its references whole |

Comparing a reference to an entity with a key of one member stays as it was: it is refused, `t.writer.id` is compared.

## A parameter that holds a key

The smallest form that adds no syntax: the type of the parameter is the entity.

```goql
query by_seat(seat: Seat) { from t in Ticket where t.seat == seat select t }
```

The C# parameter is of the key type of the entity, `SeatKey`. `optional Seat` is one that may be missing, for a `when`. A list of keys is
refused.

## C#

- One property for each column: `SeatRow`, `SeatColumn`, and `FlightSeatRow` for a part of a part.
- The entity with a composite key is equal by all of its parts, and has a `readonly record struct SeatKey(int Row,
  int Column)`, whose members are named as the properties of the parts.
- `GetAsync<Seat>(new SeatKey(3, 4))`. A key of another type is an `ArgumentException` that names the one expected.

## Migrations

The replay, `create`, `keep` and `restore`, the schema snapshot and `baseline` take a composite reference as one member
with several columns. A rename of the reference or of a part of the key renames them. No one value fills them (`ORM342`).
A member that stays and is held by other columns than it was is a change for `declare`.

The columns that are kept do not follow a rename of a part of the key, and their names alone say which part each holds.
What is kept remembers what its parts are called now, through the parts of a part too:

- `restore` of a member or of an entity is `ORM236` while a part is called otherwise than at the `keep`; once it has its
  name again the restore is taken. Two parts that exchanged their names would give each row the key of another. The name
  is that of the member, which names the column of the reference, and that of `@column`.
- A part that a `declare` took out of the key is gone, whatever has its name now, and `restore` is `ORM236` too: drop what
  was kept, or write the `restore` in a `declare`.
- In one `alter entity`, a reference is not kept after the parts of its own key are renamed, nor restored before they are
  (`ORM236`): the statement is one change of the table. Write the `keep`, or the `restore`, in a statement above. A change
  of `@column` alone is no rename here, since the columns of the reference are not named after it.
- A `declare` takes a restore to any key, and its `run` makes the columns those of the key, with their values. `create`
  writes one, and says above the `restore` which part a column was kept for, when an earlier migration renamed the part or
  took it out of the key. An entity comes back with its constraints, and one that names a part which is gone
  (`@unique(enrollment.id)`) is removed after the `restore`, in the same `declare`; `create` writes that too.

## A reference that shares members of its owner

```goql
@unique(tenant_id, id)
entity Student {
  id: Uuid @primary;
  tenant_id: Uuid;
}

entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student: Student by (tenant_id shared, id);   // FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id)
}
```

Before the colon, a member of the target; after it, the member of the owner that holds it. PostgreSQL does not apply row
level security when it checks a foreign key, so only a key that includes the tenant stops a row from pointing at a row of
another tenant.

- What is referred to is the primary key of the target and the members named. Names that are all in the primary key: the
  foreign key goes to it. Otherwise the target needs a `@unique` over exactly the primary key and them, in any order, and
  the foreign key follows the order of that constraint. The constraint is known by its columns, so that one written with a
  member that holds a shared part, beside the reference that shares it, is that constraint too.
- The members not named get a column each. At least one has to remain.
- The member of the owner has the type of the part, is required, is neither `@generated` nor `@concurrency`, may come from
  a trait or an `abstract entity`, may be shared by several references, and may be a required reference when the part is
  a reference to the same entity. A part that is optional, or of a type that identifies no row (`Json`, `JsonText`,
  `Bytes`), is not shared.
- `Student(tenant_id: tenant_id)?`: only the columns of the reference are optional. With them null there is no reference,
  and the shared columns are read as null through it (`CASE WHEN own IS NOT NULL`).
- `e.student = p` writes only the columns of the reference, and every shared part of the key has to be what the row
  holds once it is written. One that differs throws `SharedPartMismatchException`
  (`Goodb.Abstractions.Sessions`), which names the entity, the reference and the member and no value, and no row is
  written: not by an `insert`, an `update` of several rows or the `update` of a conflict, inside a transaction or out of
  one. This holds for a parameter, a `with` binding and a key copied from another reference. The one of an optional
  reference that is missing is not compared, nor is a key copied from a reference that shares the same member.
  - When the caller gives the part and the member (parameters, literals, session values, the key of a binding), C#
    compares them before the statement, as the database would hold them (a date and time to the microsecond), whether or
    not a row would have been written. The caller gives the member by assigning it, by comparing it with `==` in the
    `where` of an `update` (alone or joined by `&&`, also through the key of a reference), or, for the `update` of a
    conflict, by inserting it where the conflict key holds it. A nullable `with` binding and a `String` in a column of
    another type do not count.
  - Otherwise the statement compares them, in one round trip: PostgreSQL fails on a text that is no boolean, SQLite in a
    function of the provider, and each provider recognizes its failure.
  - A shared member that is beside the primary key of the target (under its `@unique`) is not in the key, so there is
    nothing to compare: the foreign key holds it.
  - A key of one member holds no shared part, so nothing is compared when it is given alone; the foreign key still holds
    the row to its owner's values.
- Every join, navigation, collection, shape, order and comparison uses all the pairs. `owner:` and the other options of a
  collection are unchanged.
- A collection option written on a reference whose target has no member of that name stays `ORM300`.
- Migrations: `.goml` reads the same form. A target with a key of one member only has its foreign key replaced when a
  reference starts or stops sharing. When the primary key holds the shared member the columns change, and `create` leaves
  it to `declare`; without `declare` it is `ORM236`. An entity that is kept keeps the columns and the constraints of its
  references as they were, whatever its targets become, and the rules of shared parts are asked of it again by `restore`.
  The names of the parts hold it back as they do any other (see [Migrations](#migrations)), except that of a shared part:
  the column is a member of the owner, not one that was kept. While a migration leaves the target without the `@unique`,
  the reference keeps its columns and has no foreign key.

## A key that says every column it has

A reference that shares parts puts all its columns in a key that names it, the shared ones too:

```goql
@unique(tenant_id, enrollment, sheet_date)          // UNIQUE (tenant_id, enrollment_id, student_id, sheet_date)
entity Sheet {
  id: Uuid @primary;
  tenant_id: Uuid;
  student_id: Uuid;
  sheet_date: Date;
  enrollment: Enrollment by (tenant_id shared, student_id shared, id);
}
```

The rule is as strong, as the foreign key ties `student_id` to the enrollment, but on a database that exists
`on conflict` looks for a constraint that is not there, and in `@primary` the extra column passes to whoever refers to
the entity. The meaning is unchanged, and `ORM345` warns: it names the column that came along and both ways to be exact,
which are to name the shared member too, or to name the part alone.

- `enrollment.id` in `@unique`, `@primary` and the target of `on conflict` is the column that the reference holds for the
  part `id` of its target, and no other; for a shared part it is the member of the owner that holds it. One step only:
  `a.b.c` is refused, as is a part that the reference does not have (`ORM031`). A part that is a composite reference
  itself has the columns of its own; one that it shares is named by the member that holds it, as in
  `@unique(grade.tenant_id, grade.enrollment)`, and `ORM345` does not look into it.
- An index takes a whole reference alone (`ORM508`), and so does a `@unique` with `where:` (063), which is one. `ORM345`
  is not said of it, as it has no other way out than to name the member.
- The name is kept as written wherever a constraint is compared: `add`, `remove` and `create` of migrations, renames of
  the reference and of the part included, and the grammar.
- Nothing is dropped from `@unique(enrollment)` by itself: that would forbid one id in two tenants.
- A key does not name one column by two names, such as `tenant_id` and `enrollment.tenant_id` where the member holds
  that part, or `enrollment` and `enrollment.id` (`ORM036`).
- The key of C# (`…Key`) has the columns of the key and no more.

## Not done, and left open

Referring to a `@unique` that does not include the primary key is not decided.

## Diagnostics

| Code | When |
| --- | --- |
| `ORM165` | a reference that still cannot be held: a part of the key leads to no key, or the key has more than 32 columns |
| `ORM340` | the key of an entity leads back to itself |
| `ORM341` | `@column` on a reference of several columns |
| `ORM342` | a composite reference or key where one value is expected, or compared with a key of another entity |
| `ORM343` | an entity with the name of the key type of another one, in its namespace |
| `ORM345` | warning: a `@unique` or `@primary` names a reference and has a shared column of it that it does not name |
| `ORM350` | a shared part that the target does not have |
| `ORM351` | a member of the owner that cannot hold the part |
| `ORM352` | shared parts outside the primary key without a `@unique` over them and it |
| `ORM353` | every member of the key is shared, so the reference has no column of its own |
| `ORM354` | shared parts that cannot be read, `?` before the parentheses included |
