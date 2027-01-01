# Feature 115: a period whose last day belongs to it

The end of a `postgres::no_overlap` (108) is exclusive. Tables that exist hold periods whose last day belongs to them, as a leave from
the 10th to the 12th, with an exclusion over `daterange(…, '[]')`. To store the day after would change what their data means, so their
rule stayed in a `sql` block (#412).

```goql
entity Leave {
  id: Uuid @primary
  person: Person
  first_day: Date
  last_day: Date

  rules {
    check(first_day <= last_day)
    postgres::no_overlap(first_day, last_day, per: person, includes_end: true)
  }
}
```

```sql
CONSTRAINT "leave_person_id_first_day_last_day_excl"
  EXCLUDE USING gist ("person_id" WITH =, daterange("first_day", "last_day", '[]') WITH &&)
```

## The rule

- **FR-001**: `includes_end: true` says that the last day belongs to the period. It stands in the parentheses as `per:`, `where:`
  and `name:` do, once, and takes `true` or `false` (`ORM109` otherwise). `false` means what its absence means, also in a migration, and
  `create` never writes it.
- **FR-002**: It is for two members of `Date`, or of a `scalar` over it. With `DateTime` or `LocalDateTime` it is `ORM036`, which says
  why: two bookings where one ends when the other begins would collide. `includes_end: false` is taken there.
- **FR-003**: With it the rule needs `check(start <= end)`, and `<` counts too, also turned around (`end >= start`) and as one side of
  `&&`, as 108 says of `<`. Without the check it is `ORM036`, with the line to write. PostgreSQL answers a period that ends before it
  begins with `22000`, which names no constraint. Without the option nothing changes: `<=` is not enough.
- **FR-004**: A missing end is no end, as without it. `per:`, `where:`, the name and what needs `btree_gist` are those of 108, and so is the
  refusal of a project that runs on SQLite.
- **FR-005**: The derived name is the same with and without it. Two rules over the same members in one entity need a `name:`
  (`ORM032`).

## Migrations and the database

- **FR-010**: `add` and `adopt` have the option in the file, and `remove` names the rule alone. With and without it are two rules: a
  change from one to the other is a `remove` and an `add`.
- **FR-011**: `adopt`, `apply`, `status` and `baseline` compare the bounds, as PostgreSQL writes them. `'[]'` is this rule, and `'[)'` or none
  is that of 108. `daterange(a, b + 1)` refuses the same rows and is another text, so it is not taken for it, and stays in its `sql` block.
- **FR-012**: The query of `ORM244`, which lists the pairs that overlap already, has the same bounds.

## The editors

- **FR-020**: Completion offers `includes_end:` with `true` and `false`, and the hover of the rule has it. The grammars take any
  `name: value` there and do not change; a test of each says so.

## What was seen

PostgreSQL 16, through units. A leave of one person is there from 10 to 12.

| Case | Result |
| --- | --- |
| 12 to 14; 12 to 12 | `23P01` |
| 13 to 13, and then 13 to 13 again | Taken; `23P01` |
| From 20 with no end, then a day of another year | `23P01` |
| The last day before the first | `23514`, of the check |
| An end of `DateOnly.MaxValue`, which Npgsql writes as `infinity` | Taken, and it holds every later day. `infinity` is the last value of the range and is not moved a day on |

## Out of scope

A period in one column of a range type; a start that may be the end where the end is exclusive.

## Diagnostics

No new code.
