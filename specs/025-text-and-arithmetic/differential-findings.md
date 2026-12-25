# Differential testing of the query language

Findings on `025-text-and-arithmetic` at `4894256`. Each case was run on PostgreSQL 16 and on SQLite, and compared with a
result computed in plain C# from the specs and guides. Nothing under `src/` was changed.

The numbers are stable and follow the order of discovery. By severity:

| Severity | Findings |
| --- | --- |
| Wrong rows or values, no error | **D9** (also deletes), **D13** (stored values), **D1** (also deletes), **D6** |
| PostgreSQL and SQLite answer differently | D2, D3 |
| The SQL does not run | D4, D8 |
| Invalid program accepted, or uncompilable C# with no `ORM` diagnostic | D14, D10, D11 |
| Low | D12, D5, D7 |

One open question below, the order of texts, also changes rows and the rows a `delete` removes.

## D1. SQLite compares a `Decimal` with an integer column as floating point (wrong rows, also in `delete`)

```goql
module p;

entity A {
  id: Int { constraint primary; }
  n: Int;
  d: Decimal;
}

mutation add(@id: Int, @n: Int, @d: Decimal) { insert A a { a.id = @id a.n = @n a.d = @d } }
query eq() { from a in A where a.n == a.d select a }
query gt() { from a in A where a.d > a.n select a }
query eq_p(@x: Decimal) { from a in A where a.n == @x select a }
query in_list(@x: List<Decimal>) { from a in A where a.n in @x select a }
mutation del(@x: Decimal) { delete A a where a.n == @x }
```

Data: one row `(1, n: 1, d: 1.0000000000000000001)`; `@x` is `1.0000000000000000001m`.

| Unit | Expected and PostgreSQL | SQLite |
| --- | --- | --- |
| `eq` | no row | the row |
| `gt` | the row | no row |
| `eq_p` | no row | the row |
| `in_list` | no row | the row |
| `del` | 0 rows | **deletes the row** |

Expected: C# converts the `int` to `decimal`, and the values differ. The guide says "A `Decimal` compares, sorts and is
unique by its numeric value on both databases, with all the digits of `decimal`", and 016 SC-001 asks for the same rows on
all databases.

Cause seen in the SQL: the integer column is not made a text (`Compared` in `PredicateTranslator` does it only when one
side is computed), so SQLite applies the column's `INTEGER` affinity to the `Decimal` text and converts it to `REAL`.
A computed side (`a.n + 0 == a.d`) gives the right answer. The same holds for `Byte`, `Short` and `Long` columns.

It also reaches `check` constraints: with `constraint check (d > n)`, inserting `n: 1, d: 1.0000000000000000001` succeeds on
PostgreSQL and fails on SQLite with `CHECK constraint failed`.

## D2. A `Decimal` compared with a `Double` answers differently on each database

```goql
query eq_dbl(@x: Double) { from a in A where a.d == @x select a }   # d: Decimal
```

Data: `d = 0.1000000000000000000001`, `@x = 0.1`. PostgreSQL returns the row (it compares in `double precision`), SQLite
returns none.

Expected: one answer. C# has no `==` between `decimal` and `double`, 025 FR-003 makes their arithmetic a build error, and
the guide promises that a `Decimal` compares "with all the digits of `decimal`". Either the comparison is a build error
like the arithmetic, or both databases compare it the same way. The build accepts it today, between columns too.

## D3. A `Long` compared with a `Double` answers differently on each database

```goql
query eq_dbl(@x: Double) { from a in A where a.l == @x select a }   # l: Long
```

Data: `l = 9007199254740993`, `@x = 9007199254740992.0`. PostgreSQL returns the row, as C# does (`long` converts to
`double`, and the values are then equal). SQLite returns none: it compares an integer with a real exactly. The same with
two columns (`a.l == a.g`). Breaks 016 SC-001.

## D4. `EndsWith` on a parameter or a literal breaks the SQLite statement of a unit with `when`

```goql
module p;

entity B {
  id: Int { constraint primary; }
  t: String;
}

mutation add(@id: Int, @t: String) { insert B b { b.id = @id b.t = @t } }
query q(@x: String, @id: optional Int) { from b in B where @x.EndsWith(b.t) where b.id == @id when @id order by b.id select b }
```

Data: rows `(1, "bc")`, `(2, "zz")`; call `Q("abc")`.

PostgreSQL returns row 1. SQLite throws `SqliteException: SQLite Error 1: 'incomplete input'`, whether or not `@id` is
supplied. The same happens with a literal receiver (`"abc".EndsWith(b.t)`), with a conditional `skip` or `take` in place
of the `where … when`, and in a composition (`select { e = @x.EndsWith(b.t) }`). Without any `when` it works, and so does
`b.t.EndsWith(@x)`.

Expected: 025 FR-009 and 016 FR-012 together, and 016 SC-001 (the same rows on all databases).

Cause: `PreparedStatementWriter.WriteComposed` takes the number and order of placeholders from the first dialect
(PostgreSQL) for all of them. The SQLite text of `EndsWith` writes the receiver twice and PostgreSQL writes it once, so
the SQLite text is cut after PostgreSQL's last placeholder. Any future difference in placeholder count or order between
dialects would hit the same line, so the fix belongs there (bind per dialect), not only in `EndsWith`.

## D5. A number with a fraction alone in a composition is a `Decimal`, not a `Double` (low)

```goql
query q() { from a in A select { x = 0.1, y = 0.1 + 0, z = a.id > 0 ? 0.5 : 1.5 } }
```

Both databases: `x` is `decimal`, `y` and `z` are `double`.

Expected: 025 FR-004 says that a literal that takes no type from another operand is "a `Double` when it has a fraction", as
in C#. Wrapping the literal in a computation or a choice changes the type of the generated member, so code written for one
does not compile with the other.

## D6. SQLite orders a computed `Decimal` beyond the magnitude of `decimal` as text

```goql
module p;

entity A {
  id: Int { constraint primary; }
  d: Decimal;
  e: Decimal;
}

mutation add(@id: Int, @d: Decimal, @e: Decimal) { insert A a { a.id = @id a.d = @d a.e = @e } }
query neg() { from a in A where a.d * 10 < 0 order by a.id select a }
query less() { from a in A where a.d * 10 < a.e * 100 order by a.id select a }
query sorted() { from a in A order by a.d * 10, a.id select a }
mutation del_neg() { delete A a where a.d * 10 < 0 }
```

Data (M = `decimal.MaxValue`): `(1, d: -M, e: 1)`, `(2, d: M, e: 70000000000000000000000000000)`,
`(3, d: 8000000000000000000000000000, e: 1)`.

| Unit | Expected and PostgreSQL | SQLite |
| --- | --- | --- |
| `neg` | 1 | none |
| `less` | 1, 2 | none |
| `sorted` | 1, 3, 2 | 1, 2, 3 |
| `del_neg` | 1 row | **0 rows** |

Expected: 025 FR-007a, "A value computed inside a comparison or a sort key keeps every digit". The limits section covers a
value of that size that is *stored* (reading fails) and values that differ only beyond the digits of a `decimal`, not this.

Cause: the collation `goodb_decimal` cannot parse such a number, so it takes it for "text that is not a number", which
sorts after every number, by its bytes.

## D7. A text literal of a concatenation compared with a `Char` is refused (low)

```goql
query q() { from a in A where a.chr == "ab" + a.name select a }   # chr: Char, name: String
```

The build fails with `ORM065: "ab" is not a value of type Char`. The comparison of a `Char` with a `String` is accepted
(`a.chr == a.name` and `a.chr == a.name + a.name` build), and 025 FR-008 takes `"ab"` as a `String` operand of `+`. The type
expected by the comparison leaks into the literal inside the concatenation.

## D8. `order by` over `in []` does not run on PostgreSQL

```goql
query q() { from a in A order by a.s in [] descending, a.id select a }
```

PostgreSQL: `42601: non-integer constant in ORDER BY`. SQLite runs it. `not in []` renders to `TRUE` and is the same case.
025 FR-019 takes any sortable expression that reads a member, and 016 allows the empty list. The renderer replaces the
whole comparison with `FALSE` or `TRUE` (`RenderIn`), which PostgreSQL does not take as a key.

## D9. SQLite gives a text comparison or sort key the collation of a `Decimal` compared inside it (most severe)

```goql
module p;

entity A {
  id: Int { constraint primary; }
  d: Decimal;
  s: String;
}

mutation add(@id: Int, @d: Decimal, @s: String) { insert A a { a.id = @id a.d = @d a.s = @s } }
query eq(@x: String) { from a in A where (a.d > 0 ? a.s : a.s) == @x order by a.id select a }
query sorted() { from a in A order by a.d > 0 ? a.s : a.s, a.id select a }
mutation del(@x: String) { delete A a where (a.d > 0 ? a.s : a.s) == @x }
```

Data: `d = 1` and `s` = `"1.0"`, `"1.00"`, `"10"`, `"9"`, `"-x"` (ids 1 to 5).

| Unit | Expected and PostgreSQL | SQLite |
| --- | --- | --- |
| `eq("1")` | none | 1, 2 |
| `sorted` | 5, 1, 2, 3, 4 | 1, 2, 4, 3, 5 |
| `del("1")` | 0 rows | **deletes 2 rows** |

The same with `in` and `in @list`, with the `Decimal` comparison on the other side (`a.s == (a.d > 0 ? @x : @x)`), inside a
concatenation, in a composed `Bool`, and with `a.d in [1]` as the condition. Realistic shape: codes such as `"007"` and
`"7"` become equal as soon as the choice that picks them looks at a price.

Expected: 025 FR-009/FR-013 and 016 SC-001: text compares as text, on both databases.

Cause: the SQLite renderer writes `COLLATE goodb_decimal` on the operands of the inner comparison, and SQLite lets an
explicit `COLLATE` anywhere inside an expression decide the collation of the whole expression. An enclosing text comparison
or `ORDER BY` term has no `COLLATE` of its own to override it.

## D10. Invalid units produce C# that does not compile, without a diagnostic of the language

Schema: `entity A { id: Int { constraint primary; } name: String; }`. Each line below builds into a C# error inside the
generated file and reports no `ORM` diagnostic.

| Unit | C# error |
| --- | --- |
| `query q() { from a in A select { a_b = a.id, aB = a.name } }` | CS0100, CS0102 (two names, one in PascalCase) |
| `query q() { from a in A select { a.name, a.name } }` (the shape form reports ORM028) | CS0100, CS0102 |
| `mutation u() { update A a where a.id == 1 set { a.id = 2 } returning { a.name, a.name } }` | CS0100, CS0102 |
| `query q() { from a in A select { equals = a.id } }`, also `to_string`, `get_hash_code` | CS8866 |
| `… select { equality_contract = a.id } }`, also `print_members` | CS0102 |
| `… select { clone = a.id } }` | CS8859 |
| `… select { q_result = a.id } }` (the name of the generated record) | CS0542 |
| `… select { _ = a.id } }` | CS1001 |
| two queries named `q`, or `q` and `Q` (the same for mutations) | CS0111 |
| entity member `equals`, `to_string`, `get_hash_code`, `get_type` | CS8866, CS0102 |
| entity member `clone`; `_` | CS8859; CS1001 |
| entity member with the name of its entity (`entity A { a: String; }`, `entity Status { status: String; }`) | CS0542 |

## D11. Write blocks that no database can run are accepted

| Unit | PostgreSQL | SQLite |
| --- | --- | --- |
| `update A a where a.id == 1 set { a.name = "x" a.name = "y" }` | `42601: multiple assignments to same column` | writes `"y"`, 1 row |
| `update A a where a.id == 1 set { }` | syntax error | syntax error |
| `insert A a { }` | syntax error | syntax error |
| `insert A a { a.id = 9 }` (the required `name` is missing) | `23502` not-null violation | `NOT NULL constraint failed` |

All four build without a diagnostic. The first also answers differently on each database.

## D12. A unit named like a member of `ISession` or `object` is never called (low)

`query get_type() { from a in A select a }` builds, and `session.GetType()` calls `object.GetType`, not the query. The same
holds for `mutation dispose_async()`: by the C# binding rule `await session.DisposeAsync()` disposes the session and writes
nothing (read from the rule, not run). The
extension method is shadowed by the instance method; the build should refuse such a name (`ORM064`).

## D13. A literal or a lone parameter written to a member is not checked against its type (wrong values stored)

```goql
module p;

entity A {
  id: Int { constraint primary; }
  u8: Byte?;    i16: Short?;  i32: Int?;   i64: Long?;  chr: Char?;  str: String?;
  flag: Bool?;  uid: Uuid?;   day: Date?;  tod: Time?;  json: Json?;
}

mutation add(@id: Int) { insert A a { a.id = @id } }
mutation set_i32(@id: Int, @v: Double) { update A a where a.id == @id set { a.i32 = @v } }
mutation set_lit(@id: Int) { update A a where a.id == @id set { a.i32 = 1.5 } }   # one unit per literal below
```

Data: one row per case, written by the unit and read back. All of these build without a diagnostic.

| Assignment | PostgreSQL | SQLite |
| --- | --- | --- |
| `a.i32 = 1.5` | stores **2** | stores **1** |
| `a.i32 = @v` (`Double`, 1.5) | stores **2** | stores **1** |
| `a.i32 = @v` (`String`, `"12abc"`) | `42804` | stores the text, **read back as 12** |
| `a.i64 = 9223372036854775808` | the statement fails (`UInt64`) | **stores -9223372036854775808** |
| `a.chr = "ab"` | **stores `a`** | stores a text that reads back as `\0` |
| `a.chr = "😀"` (two UTF-16 units) | stores a replacement character | reads back as `\0` |
| `a.chr = ""` | stores a value the read fails on | reads back as `\0` |
| `a.flag = "true"` | `42804` | **reads back as `false`** |
| `a.u8 = 300` | stores it; every read of the row fails (`OverflowException`) | the same |
| `a.i16 = 40000` | `22003` | stores it; every read of the row fails |
| `a.id = 2147483648` in an `insert` | the statement fails (`UInt32`) | stores it; **every read of the table fails** |
| `a.str = 1` | stores `"1"` | stores `"1"` |
| `a.uid = "00000000-…-0001"`, `a.day = "2024-02-29"`, `a.tod = "12:00"` | `42804` (the SQL does not run) | stores it |
| `a.uid = "nope"`, `a.day = "2024-13-45"`, `a.tod = "99:99"` | `42804` | stores it; every read of the row fails |
| `a.json = "not json"` | `22P02` | stores it |

Expected: a build error (`ORM065`), as for the same value written as a computation (`a.i32 = @v + 0` and
`a.i32 = a.i32 + 1.5` are refused: "which C# does not convert without a cast") or compared in `where`. 025 FR-016 says a
computed value MUST convert to the member and that a lone parameter or literal "keeps the rules it had", so no sentence of
025 is broken by the acceptance itself; what is broken is the parity of the two databases (016 SC-001) and SQL that runs.
The code is `AssignmentTranslator.Bound`, which takes the text of the literal or the parameter whatever its type. A `uuid`,
`date` or `time` literal needs either a refusal or a typed parameter.

`Byte`, `Short` and `Int` out of range are refused for a negative value (`a.u8 = -1`) but not for a large one.

## D14. A number literal that C# cannot read gives uncompilable code

| Where | Error of the generated file |
| --- | --- |
| `set { a.f64 = 5. }`, `insert A a { a.f64 = 5. }` (the same with `Float`) | `CS1001` |
| `set { a.f32 = 99999999999999999999999999999999999999999 }` | `ORM065` (refused, correctly) |
| `set { a.f32 = 340000000000000000000000000000000000000 }` | `CS1021` |
| `set { a.f64 = 99999999999999999999999999999999999999999 }` (`Double`) | `CS1021` |
| `where a.f64 == 5.` | `CS1061` (`'int' does not contain a definition for 'd'`) |
| `select { x = 5. }` | `CS1061` (the same with `'m'`) |

Expected: an `ORM` diagnostic, or C# that compiles (`5d`, `340000000000000000000000000000000000000f`). The lexer takes `5.`
as a number.

## Open questions (no sentence of a spec or guide settles them)

**Text order follows the collation of each database** (the most serious of these: it also changes what a `delete`
removes).

```goql
entity A { id: Int { constraint primary; } s: String; c: Char; }

query ord() { from a in A order by a.s, a.id select a }
query lt(@x: String) { from a in A where a.s < @x order by a.id select a }
query page() { from a in A order by a.s take 2 select a }
mutation del(@x: String) { delete A a where a.s < @x }
```

Data, ids 1 to 6: `"b"`, `"B"`, `"a"`, `"_x"`, `"é"`, `"f"`; PostgreSQL 16 on Debian (glibc), database collation
`en_US.utf8`.

| Unit | PostgreSQL | SQLite |
| --- | --- | --- |
| `ord` | 3,1,2,5,6,4 | 2,4,3,1,6,5 |
| `lt("b")` | 3 | 2,3,4 |
| `page` | 3,1 | 2,4 |
| `del("b")` | 1 row | 3 rows |

SQLite orders by bytes. No spec promises a text order, and the Limits of 025 name the collation only for case rules.
The tests cannot see it: they run `postgres:16-alpine`, whose `en_US.utf8` orders like bytes. Either promise one order
(`COLLATE "C"` on PostgreSQL) or document the difference.

- `Int` compared with `Float`: `16777217 == 16777216f` is false on both databases, while C# converts the `int` to `float`
  and answers true.
- `i.flag = i.n in []` with an optional `n` is refused (`ORM065`: "this value can be null"), although the guide says `in []`
  matches nothing, so the value is never NULL.
- `select { }` is accepted and returns the whole entity.
- `with true = (…)` is accepted as a binding name, and the name then reads as the literal.
- Some `ORM046`, `ORM047` and `ORM065` errors of a written literal are reported at line 1, column 1 of the file
  (`a.u8 = -1`, `a.dec = 79228162514264337593543950336`, `a.at = 1`).
- An entity named `String`, `Int`, `Decimal` or `DateTime` with a reference to itself reports `ORM011` "unknown member":
  the reference is read as the scalar.

## How the programs were generated

The generator is not committed: it is some 1,200 lines of Python and C#, written to hunt and not to be maintained.

- A seeded Python script writes, per batch, about 400 units over a schema of teams, owners, items and tags with every
  type required and optional, two levels of references and a to-many: nested `&&`, `||`, `!`, comparisons, `in` and
  `not in`, `where … when`, `?:`, `??`, `like`, arithmetic, `order by` expressions, `skip` and `take`, shapes,
  compositions, `update` and `delete` (inside a rolled-back transaction), and for each unit the same expression as plain C#.
- The C# oracle follows the specs and guides: NULL as in SQL, NULL order as C# `OrderBy`, exact `decimal`, ordinal text.
  A case that overflows, divides by zero or needs more digits than `decimal` holds is skipped, as those are documented.
- One batch is one assembly; it builds and runs on PostgreSQL 16 and SQLite in under 10 seconds.
- A second program mutates tokens of those units in process (removed, duplicated and swapped tokens, other members,
  operators, types and methods) and compiles what the generator emits: in 24,000 mutants over seeds 2 to 7, no generator
  crash and no C# error without an `ORM` diagnostic. The defects of D10 and D14 need names and literals it does not write.
- Not generated at random, only probed by hand: `insert`, `with`, `returning` and literals written to members.

