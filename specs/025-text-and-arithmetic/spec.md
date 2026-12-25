# Feature Specification: Text Matching and Arithmetic in Expressions

**Feature Branch**: `025-text-and-arithmetic`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: The expression tree of 016 lacks what everyday queries miss most: matching text, computing, and ordering by something other than a
member of the row.

## Context

A unit could compare members, parameters and literals, and nothing else. Changing a value in place (`stock - n`) needed a read and a write,
and `order by` took only a member of the row.

The language reads like C#, so types and precedence follow C#. NULL follows SQL, as it already does for comparisons (016). The statement is
fixed at build time, one text per dialect.

## Requirements

### Grammar

- **FR-001**: From the loosest: `c ? a : b`; `??` (right associative); `||`; `&&`; comparison (with `in`, `is` and `like`, which do not
  chain); `+ -`; `* / %`; unary `! -`; postfix `.name` and `.name(…)`.
- **FR-002**: These expressions are accepted in `where`, in the members of a composition (`select { x = … }`), in `order by` and on the
  right side of an assignment. A `check` keeps the rules of 016: it takes none of what this feature adds, except the arithmetic over whole numbers and `Double` that `main` allows in a check, with `& | ~` over whole numbers. `Decimal` and `Float` arithmetic stays refused there (`ORM132`), as SQLite would compute it in another way.

### Numbers

- **FR-003**: `+ - * / %` and unary `-` take numbers. The result type is that of C#:

  | Operands | Result |
  | --- | --- |
  | `Byte`, `Short`, `Int` with each other | `Int` |
  | `Long` with `Byte` … `Long` | `Long` |
  | `Float` with `Byte` … `Float` | `Float` |
  | `Double` with `Byte` … `Double` | `Double` |
  | `Decimal` with `Byte` … `Long` or `Decimal` | `Decimal` |
  | `Decimal` with `Float` or `Double` | build error |
  | `Char`, `Bool`, `Uuid`, temporal or JSON values | build error |

  Unary `-` gives `Int` for `Byte`, `Short` and `Int`, and the operand's type otherwise.
- **FR-004**: A number literal takes the type of the other operand when it is a value of that type. Otherwise it is an `Int`, a `Long` or a
  `Decimal` when it is whole, and a `Double` when it has a fraction.
- **FR-005**: Integer division truncates towards zero and `%` takes the sign of the dividend, as in C#. A literal zero divisor of an integer
  or `Decimal` is a build error.
- **FR-006**: `%` of a `Float` or `Double` is a build error: PostgreSQL has none, and SQLite truncates the operands to integers.
- **FR-007**: `Decimal` arithmetic MUST give the same digits on both databases. `+ - * %` are exact. `/` is rounded to **12 decimal places**,
  half away from zero. SQLite computes it with functions that the provider registers on every connection (`goodb_decimal_add`, `_sub`,
  `_mul`, `_div`, `_mod`, `_neg`, `_fit`), because its own operators would use floating point.
- **FR-003a**: A `Decimal` MUST NOT be compared with a `Float` or a `Double`, between members, parameters or the elements of a list: it is
  a build error, as in C# and as their arithmetic is. A literal is not affected, because it takes the type of the other side.
- **FR-003b**: A whole number compared with a `Float` or a `Double` is converted to it first, as in C#, on both databases: a `Long` past
  2^53 equals the `Double` it rounds to, and an `Int` past 2^24 the `Float` it rounds to. The same holds for lists, choices and `check`. A
  comparison that converts an integer column does not use the column's index.
- **FR-007b**: A whole number compared with a `Decimal` MUST be compared exactly, as C# does after converting it, on both databases and
  wherever a comparison is written: members, parameters, literals, lists, `min`, `max`, `check`, `update` and `delete`. SQLite would turn
  a `Decimal` into floating point beside an integer column, so the generated SQL makes the whole number a text there. An equality with a
  column still narrows the rows with the column's index, unless the other side holds a condition, as a choice (`?:`)
  does: narrowing writes
  that side a second time, which would double the statement with every level of such comparisons. A range comparison of
  an integer column with a `Decimal` does not use one.
- **FR-007c**: The definition of a `check`, `min`, `max`, `range` or `one_of` that compares a whole number as FR-003b or FR-007b says
  changes, an exception to 016 SC-004: it writes the conversion as `CAST("column" AS …)`. A migration of an unchanged schema drops and adds
  such a constraint once, and the drop needs `--allow-destructive`.
- **FR-007a**: A computed `Decimal` that a statement stores or returns is rounded, only when it has more, to **28 significant digits** (at
  most 28 places), half away from zero, on both databases: it is what a `decimal` holds, and Npgsql cannot read a longer `numeric`. A value
  computed inside a comparison or a sort key keeps every digit.

### Text

- **FR-008**: `+` concatenates when both sides are `String` or `Char` and at least one is a `String`. Text with a number is a build error.
  A NULL side gives NULL (C# would give the other text).
- **FR-009**: `s.Contains(x)`, `s.StartsWith(x)` and `s.EndsWith(x)` take `x` literally (`%` and `_` are not wildcards) and are
  case-sensitive. An empty `x` matches every text that is not NULL. `s` is a `String`; `x` is a `String` or a `Char`.
- **FR-010**: `s like "pattern"` takes a literal pattern: `%` is any run, `_` one character, and `\%`, `\_`, `\\` are those characters
  (a backslash of the pattern is written `\\` in the text literal).
  It is case-sensitive. A pattern that is not a literal is a build error that suggests `Contains` or `StartsWith`. A pattern with another
  escape or with a control character is a build error.
- **FR-011**: `s.ToLower()`, `s.ToUpper()`, `s.Trim()` give a `String` and `s.Length` an `Int`. `Trim` removes what C# `char.IsWhiteSpace`
  accepts. SQLite changes the case of ASCII letters only, which a build warning says (ORM066).
- **FR-012**: `!` applies to a call that returns `Bool`.

### Choice

- **FR-013**: `c ? a : b` takes a `Bool` condition and two values of one type: the same type, or numbers of which one converts implicitly to
  the other. A NULL condition takes `b`.
- **FR-014**: `a ?? b` takes two values of one type, under the same rule. `a` must be able to be NULL when it is not a `String`.
- **FR-015**: A `DateTime` never meets a `LocalDateTime` (ORM048).

### Assignment

- **FR-016**: The right side of an assignment is a value. A computed value MUST convert implicitly to the member, as in C#, and MUST NOT be
  able to be NULL when the member is required. A lone parameter, literal, `std::now()` or binding keeps the rules it had.
- **FR-017**: `+=` and `-=` add to and subtract from the stored value of the member: `p.stock -= n` is `p.stock = p.stock - n`, with the
  right side only required to convert to the member (as C# compound assignment). `+=` also concatenates text.
- **FR-018**: A computed value reads members of the row being changed, not through a reference. An `insert` has no row to read, so it takes
  neither members nor `+=`.

### Order

- **FR-019**: `order by` takes any sortable expression that reads at least one member, through references too.
- **FR-020**: A key that can be NULL (an optional member, a member reached through an optional reference, or an expression with such an
  operand) sorts as FR-027 of 016 says: first ascending, last descending, on both levels of a paged query.

### Names

A parameter is written by its name alone (016 FR-010), so a calculation reads members only through their alias.

- **FR-021**: `p.total = p.total + amount`, `select { total = p.price * p.quantity }` and `order by p.a + p.b` read every member through
  its alias. A bare name is never taken for a member, not even when it could be nothing else: the error shows `p.total`.
- **FR-022**: A calculation assigned to a member that uses a bare name equal to that member, and does not read the member through its
  alias, is a build error (ORM072): in `p.total = total + amount`, write `p.total` for the member, or give the parameter another name.
  `p.total = total`, `p.total = p.total + total` and `p.total += total` are valid. An `insert` reads no member, so there the parameter
  needs another name.
- **FR-023**: A comparison of an expression with itself (ORM070) and a condition of a `where` that reads no member (ORM071) are build
  errors (016 FR-030). `s.Contains(s)`, `s.StartsWith(s)` and `s.EndsWith(s)` compare a value with itself too.

## Limits

- **Overflow** of literals alone (`n > 2000000000 * 2`) does not build where the type it is computed in cannot hold it, and
  neither does a whole divisor that they compute to be zero. That of values differs. PostgreSQL fails the statement. SQLite computes integers in 64 bits: it stores a result beyond the range of an `Int`
  or a `Short`, and a `Long` sum beyond its range as a floating-point number; reading the row afterwards fails. On PostgreSQL, where a `Byte` is a
  `smallint`, the SQL of `+=` and `-=` makes the statement fail outside 0 to 255; SQLite stores the number, and reading it fails.
- **Division by zero** differs. PostgreSQL fails the statement. SQLite gives NULL for integers and real numbers: a `where` drops the row, a
  required column refuses it, an optional column stores it, and a
  selected value that is required fails to read. A `Decimal` division by zero fails on both.
- A `check` that divides by a column (`n / d > 0`, or `%`) fails the statement on PostgreSQL where the column is 0, and on
  SQLite computes NULL, so the row is accepted.
- A `check` states the type of an operation (`CAST(… AS integer)`, `bigint` or `double precision`) where PostgreSQL would
  compute in another one than C#, so that definition changes once, as FR-007c says of a conversion.
- A `Float` is computed with single precision on PostgreSQL and with double precision on SQLite, so the last digits can differ.
- A `Decimal` beyond the magnitude of a `decimal` is stored, and reading it fails. Both databases compare and sort such a value, and one
  with more digits than a `decimal` holds, by its number.
- `Length` counts code points, not the UTF-16 units of C#.
- The case rules of PostgreSQL follow the collation of the database.
