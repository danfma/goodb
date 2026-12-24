# Differential testing of the query language

Findings on `025-text-and-arithmetic` at `4894256`. Each case was run on PostgreSQL 16 and on SQLite, and compared with a
result computed in plain C# from the specs and guides. Nothing under `src/` was changed.

Sorted by severity inside the list; the numbers are stable and follow the order of discovery.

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
