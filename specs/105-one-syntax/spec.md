# Feature 105: what the language brings is written as what a user declares

GoodbQL had three ways to compute from a value: a declared function is `net(o.total)`, `std::now()` has two colons, and
a text has the methods of C#, `s.name.ToUpper()`. A user can write only the first. From now on there is only that one.

**This is a break.** Every form that goes is converted by the tool, and is an error that shows the new one.

## The rules

1. **A value carries no functions.** `.` reads what is there: a member, or a part of a date. To compute is `f(x)`.
2. **A computed member exists only by an `extension`**, and takes no parameters ([106](../106-extensions/spec.md)).
3. **A name is a function or a member, never both.** There is no `upper(s.name)` beside `s.name.upper`.
4. **The functions of the language need no prefix**, as `count` and `sum` have none. A function of the module with the
   same name wins, and `std.lower(x)` is then that of the language.
5. **`::` says one thing: only in this database.** It follows `postgres` or `sqlite`, and nothing else.

| Before | After |
| --- | --- |
| `s.name.ToUpper()`, `.ToLower()`, `.Trim()` | `upper(s.name)`, `lower(s.name)`, `trim(s.name)` |
| `s.name.StartsWith(x)`, `.EndsWith(x)`, `.Contains(x)` | `starts_with(s.name, x)`, `ends_with(s.name, x)`, `contains(s.name, x)` |
| `s.name.Length`, `p.data.Length` | `length(s.name)`, `length(p.data)` |
| `b.tags.Contains(x)` | `x in b.tags`, which exists |
| `!b.tags.Contains(x)` | `x not in b.tags`, which exists |
| `m.ContainsKey(k)` | `has_key(m, k)` |
| `std::now()` | `now()` |
| `session::tenant_id` | `session.tenant_id` |

Not changed: `s.day.year` and the other parts of a date, which are parts of the value; the operators, `in zone` and `like`
among them; `postgres::"…"`, `postgres::policy(…)`, `sqlite::sql { … }` and the like; and the SQL of every form above.

## The functions of the language

| Function | Takes | Gives |
| --- | --- | --- |
| `upper(text)`, `lower(text)`, `trim(text)` | `String` | `String` |
| `starts_with(text, start)`, `ends_with(text, end)`, `contains(text, part)` | two `String` | `Bool` |
| `length(value)` | `String` or `Bytes` | `Int` |
| `has_key(map, key)` | a `Map` and its key | `Bool` |
| `now()` | | `DateTime` |

- **FR-001**: Each means what the form that it replaces means, on both databases: the same SQL, the same types, and the same
  warnings (`ORM066`, of letters outside of ASCII on SQLite). A scalar over `String` is taken as a `String`.
- **FR-002**: Where the first argument is missing, the result is missing. The rules about an optional parameter of the unit
  (`ORM065`) hold as before.
- **FR-003**: They are called where the form that they replace is read. What a `check` or a policy refuses today, it still
  refuses, with a message that names the new form.
- **FR-004**: `upper`, `lower`, `trim` and `length` may be the key of an `index` or of a `unique`
  ([101](../101-index-functions/spec.md)) with no declaration: `unique(lower(email))`. The others may not.
- **FR-005**: `@default(now())` and `@default(session.tenant_id)` take the place of the annotations with `::`.

## Names

- **FR-010**: `f(…)` is looked for in the module first, and then in the language. A project that declares
  `function lower(value: String): String = "lower"` keeps its own in every unit, and nothing in it changes.
- **FR-011**: `std.f(…)` is always that of the language. It may be written where nothing hides it, as `module.f(…)` may be
  inside its own module.
- **FR-012**: The names of these functions are free for everything that is no function. A parameter `now: DateTime` is
  common, and `now` is that parameter while `now()` is the clock. This is wider than the rule for declared functions, whose
  name no row, `let` or parameter of the module takes (`ORM371`).
- **FR-013**: `std`, `session` and `pg` name no module, row, `let`, `with`, lambda or parameter, since `std.x` and
  `session.x` have to mean one thing. `pg` is kept for a module of functions of PostgreSQL, which is not part of this.
- **FR-014**: A member of an entity may be called `session`, as a table of the sessions of users has one. After a row there
  is no doubt: `b.session.id`. In the `rules` of that entity, where members have no row before them, `session.id` would have
  two meanings. It is refused there, and the message says to rename the member and keep the column with `@column`.
- **FR-015**: `session.x` is looked for in the module where it is written, as `session::x` is. What a session value is does
  not change: its type takes no `?`, C# has to give it, and a session opened without it throws before anything is sent.

## The old forms

- **FR-020**: Each old form is `ORM105` at its place, with the whole new text of that call and not of a sample.
- **FR-021**: `tooling/convert-annotations` rewrites all of them, in `.goql`, in `.goml`, and in the GoodbQL inside C# and
  Markdown. Calls in calls are turned inside out: `a.name.Trim().ToLower()` is `lower(trim(a.name))`. `?.` before a method
  goes away, and that of the path before it stays: `b.author?.name.ToUpper()` is `upper(b.author?.name)`.
- **FR-022**: Where the module declares a function with the name of one of the language, the converter writes `std.lower(x)`
  for `x.ToLower()`, so that the meaning stays.
- **FR-023**: `.Contains` is of a text or of a collection. The converter reads the schema to tell which. Where it cannot, it
  leaves the call and prints a note with the line.
- **FR-024**: An applied migration is converted, then recorded with `goodb migration mark --converted`. The schema that it
  leaves is the same, so `create` finds nothing to do after the conversion.

## Editors

Completion offers the functions of the language where an expression starts, with what they take, and no longer after the
`.` of a text. After `session.` it offers the session values. Both grammars, the Zed extension and the Orca plugin follow.

## What proves it

- **SC-001**: The SQL of every unit of the conformance and of the parity tests is the same, byte by byte, before and after
  the conversion. A test compares them, and it is the main proof of this feature.
- **SC-002**: The converter, run a second time, changes nothing.
- **SC-003**: Every old form of the table has a test of its error, and one of its conversion inside another call.

## Later

- The functions of this page declared in `.goql` files of Goodb itself, by the means that a user has. It needs a body for
  each database and SQL inside a body. The compiler keeps the operators, the aggregates, the collections and the arithmetic
  of `Decimal`, and what it judges at build time, as a constant zone that does not exist.
- `pg`: a module with functions of PostgreSQL, each one with a real case.
- `datetime(day, time, zone)` (#294), the first function that is added under these rules.
