# Queries And Mutations

GoodbQL unit files use the `.goql` extension. They contain read `query` units and write `mutation` units.

The grammar is a LINQ-style syntax with explicit aliases, alias-qualified members, brace-delimited blocks, and C#/TypeScript-style operators.
A parameter is written by its name alone, where it is declared and where it is used, as in a C# lambda or a LINQ query. `@` belongs to
the annotations of the schema and is not used in a unit (`ORM060`).

## Query

```goql
query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
```

A query is `from`, then clauses, then `select`:

```text
from -> (where | let | join | left join | order by | skip | take)* -> select [distinct]
```

Clauses apply in the order they are written. A clause after `skip` or `take` applies to the rows of the page, which keep their
order as a tiebreaker:

```goql
query cheapest_of_the_biggest() {
  from o in Order
  order by o.total descending
  take 10
  order by o.total
  select o
}
```

`skip` comes before `take`, and neither is repeated without another clause in between (`ORM025`).

Members are always read through their alias, such as `u.email`. See [Names](#names).

## Names

A member has the alias of its entity in front (`p.name`), so a bare name in an expression is never a member. It is a parameter, a
`with` binding, or a name that a clause introduces.

```goql
query search(name: optional String, ids: List<Int>, page: Int) {
  from p in Product
  where p.name == name when name
  where p.id in ids
  order by p.id
  skip page take 20
  select p
}
```

- **One name, one thing.** A parameter and an alias, a parameter and a `with` binding, or a binding and an alias cannot share a name
  (`ORM064`, naming both). An inner scope does not hide an outer name. The command in the parentheses of a `with` binding is a scope of
  its own, which sees the parameters and the bindings before it, so two bindings may use the same alias inside their parentheses.
- **Unknown names.** A bare name that is none of these is a build error that suggests the closest name in scope (`ORM012`), or
  `p.name` when the entity in scope has that member (`ORM024`).
- **Words of the language** such as `order`, `by`, `from`, `skip`, `take` or `when` can name a parameter: the position decides, as in
  `skip skip take take` or `x.order = order`. `true`, `false`, `null` and `not` cannot (`ORM064`).

### A forgotten alias

`where id == id` would compare a parameter with itself and, in a `delete`, remove every row. It does not build:

- a comparison of an expression with itself is an error everywhere, `p.id == p.id` and `s.Contains(s)` included (`ORM070`);
- each condition joined by `&&` at the top of a `where` has to read a member, so `id == 1` and `all` alone are errors that suggest the
  alias (`ORM071`). Inside `||` a condition without a member is valid, as in `all || p.owner == owner`;
- in a calculation assigned to a member, a bare name equal to that member is an error when the calculation does not read the member
  itself (`ORM072`): in `p.total = total + amount`, write `p.total` for the member, or give the parameter another name.
  `p.total = total`, `p.total = p.total + total` and `p.total += total` are valid. In an `insert` no member can be read, so the
  parameter needs another name.

The conditions of a schema `check` name members without an alias and have no parameters; these rules do not apply to them.

## Order

`order by` takes any sortable expression that reads at least one member, each key `ascending` (the default) or `descending`:

```goql
query posts_by_weight(bonus: Int) {
  from p in Post
  order by p.author.name, p.title.Length * 2 + bonus descending, p.summary ?? p.title
  select p
}
```

A member may be reached through references. An `optional` parameter cannot appear in `order by` or in `select`. A key that can be missing
(an optional member, one behind an optional reference, or an expression with such an operand) follows the same rule. A missing value sorts as in C# `OrderBy` on every
database: first when ascending, last when descending.

PostgreSQL does the opposite by itself, so for such a key the SQL says `NULLS FIRST` or `NULLS LAST`. An index with the default
order cannot serve such a clause, and PostgreSQL sorts the rows instead. Where that matters, create the index in your own migration as
`(column ASC NULLS FIRST)`, which serves a sort on that column in either direction. Required members, and SQLite, are not affected.

### Text

The order of texts is the database's: Goodb writes no `COLLATE`, for `order by` as for `<`, `<=`, `>` and `>=` between texts.
PostgreSQL follows the collation of the database; SQLite compares bytes, so capital letters come before small ones and accented
letters come last. With the words `ana`, `Bruno` and `Álvaro`:

```goql
query words_in_order() { from w in Word order by w.text select { w.text } }

mutation remove_words_below(bound: String) { delete Word w where w.text < bound }
```

| | PostgreSQL (`en_US.utf8`) | SQLite |
| --- | --- | --- |
| `words_in_order()` | `Álvaro`, `ana`, `Bruno` | `Bruno`, `ana`, `Álvaro` |
| `remove_words_below("C")` removes | all three | `Bruno` |

So the collation also decides which rows a range filter of an `update` or a `delete` reaches. `==` and `!=` are not affected by it
(with a deterministic collation, which PostgreSQL databases have unless one of your own says otherwise). The collation of a PostgreSQL
database depends on where it was created: the `-alpine` images, for one, order `en_US.utf8` as bytes.

## Projection Query

```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  order by u.email ascending
  select {
    u.id
    u.email
  }
}
```

`select u` returns full entities. `select { ... }` returns a distinct generated projection type with exactly the selected members.

## Parameters

The generated method declares the parameters in the order of the unit, so every required parameter comes before the optional ones
(`ORM063`). `List<T>` declares a list, which becomes an `IReadOnlyList<T>`. A parameter cannot start with `__`
(`ORM117`) or be declared twice (`ORM130`).

`name: Type?` is a parameter whose value may be missing, written as a member is. See
[writing a missing value](#writing-a-missing-value).

## The Key Of A Reference

The row that refers holds the key of its target, so reading members of that key alone joins nothing:

```goql
query badges_of(owner: Long) {
  from b in Badge
  where b.owner.id == owner
  order by b.owner.id
  select b { id, owner: { id } }
}
```

This is so in `where`, `order by`, `select`, shapes, `let`, aggregates, and the `where` of an `update` or a `delete`, for
a key of one member or of several. An optional reference that is not there reads as `null`, as through a join.

The target is joined when something else is read from it: another member, a collection, or a shape that names either. The
join is of the whole row, so a shape such as `owner: { id, name }` reads its `id` from the joined row too.

One value is read through the join all the same: where a part of the key is itself a reference that shares a column with
another part, the member that it shares (`p.slot.shelf.buffet.id`, for which `p.slot.buffet.id` joins nothing).

What is read from the row is what the row holds, whether or not its target can be read. Where a join would leave a row out,
reading the key alone keeps it:

- in a database that has no foreign key for the reference ([baseline](existing-databases.md#migrations-the-baseline)), a row
  that points at no row;
- a row that points at one that a [policy](multi-tenancy.md) of the target hides. The policy of the entity of the row
  holds as ever, but the policy of the target does not filter the rows that refer to it. To keep only rows whose target the
  session can read, read a member of it that is not of its key, or say the condition on the entity that refers.

## References To A Composite Key

A [reference to an entity with a composite key](goodbql-schema.md#references-to-a-composite-key) is used as any other. Each
form works on every column of it:

```goql
query by_slot(slot: Slot) {
  from r in Reservation
  where r.slot == slot
  order by r.slot
  select { id = r.id, row = r.slot.row, label = r.slot.label }
}
```

| Form | What it does |
| --- | --- |
| `r.slot = slot` | writes every column; a parameter or a `with` binding that holds a key of `Slot` |
| `==`, `!=` | equal when every column is, different when any is |
| `is null`, `is not null` | as for any optional member |
| `r.slot.row` | read from the row itself, without a join |
| `r.slot.label` | one join, on every column |
| shapes, `join`, `let`, `order by` (in the order of the key), `matched by`, collections | every column |

**A parameter** whose type is an entity with a composite key holds a key of it: `slot: Slot` is a `SlotKey` in C#, and
`optional Slot` is one that may be missing. An entity with a key of one member is no type of a parameter (`ORM553`, which
names the type to write): `visit: Int`, not `visit: Visit`. A name that several other modules declare takes its module,
`venue: hall.Venue` (`ORM043`). A list of entities is refused (`ORM555`): a `List` parameter holds only value types and
scalars, or [records](#an-insert-from-a-list) in a mutation. Anywhere one value is expected, such as `<`, `+` or a
member of a `select`, the reference is `ORM342`: name its parts.

## A Reference Compared With Its Key

A reference to an entity with a key of one member is compared, with `==` and `!=`, with a parameter or a `with` binding of
the type of that key, or of a scalar over it. It reads the foreign key column of the row, without a join. A reference declared
with [members that it shares](goodbql-schema.md#references-that-share-members-of-the-owner) is not compared so: name its key.

```goql
query badges_of(owner: Long) { from b in Badge where b.owner == owner select b }
```

Everything else names the member: a literal, another reference, `<`, `in`, `order by` and `select` take `b.owner.id`
(`ORM065`).

## References That Share Members

A [reference that shares members of its owner](goodbql-schema.md#references-that-share-members-of-the-owner) is read,
compared and followed with every pair of columns. It is written with its own columns only:

```goql
mutation move(id: Uuid, tenant: Uuid, student: Uuid) {
  update Enrollment e where e.id == id && e.tenant_id == tenant set { e.student = student }
}
```

- `e.student = …` writes `student_id` alone. The shared member is assigned by its own member (`e.tenant_id = …`), and an
  `insert` that leaves it out is the same error as for any required member.
- When the key of the target is composite, the parameter or `with` binding that is assigned holds a whole key, and **its
  shared parts have to be those of the row**: the values that the row holds once it is written. Otherwise the call throws
  [`SharedPartMismatchException`](#a-key-of-another-owner). The same holds for a key copied from another reference
  (`e.mentor = e.other`), and for the `update` of a conflict. An optional reference that is given none is not compared.
- When the key of the target does not hold the shared member (a key of one member, or a member that is only in the
  `@unique` beside the key), there is nothing to compare: the foreign key alone refuses a row of another owner.
- `r.a == r.b` between two such references compares every pair.
- A `Set` of them in a shape selects every member of the key of the element, the shared one included.

### A Key Of Another Owner

```csharp
try
{
    await session.Move(id, tenant, student); // student.TenantId has to be the tenant of the enrollment
}
catch (SharedPartMismatchException mismatch)
{
    // mismatch.Entity "school.Enrollment", mismatch.Reference "student", mismatch.Member "tenant_id"
    // mismatch.Position is the 0-based index in an insert from a list, or null otherwise
}
```

No row is written, also by an `update` that reaches several rows of which one differs. The exception names no value, and
is not how "no row was found" looks: that stays a count of 0 or a null result. For an item of an `insert` from a list,
`Position` gives the zero-based index of the item and the message also names the index and the list parameter; without a
list, or when the database found the mismatch, `Position` is `null`.

- When the statement gives both values, they are compared before anything is sent, so a transaction of yours stays able
  to commit. A date and time is compared to the microsecond, as it is stored. Parameters, members of a
  `record` (for a list, those of each item), literals, session values and the key of a `with` binding are values it gives, and the statement gives the shared member by one of:
  - assigning it (`e.tenant_id = tenant`);
  - in the `where` of an `update`, comparing it with `==`, alone or joined by `&&`
    (`where e.tenant_id == tenant && e.id == id`, or by the key of a reference, `e.holder.id == holder`);
  - for `else update`, writing it in the insert where `matched by` holds it
    (`matched by e.tenant_id, e.id`).
- As in an `insert`, the comparison comes first, whatever rows are there. An `update` that would reach no row throws
  instead of answering 0 or null. An upsert whose `update` of the conflict is given a key of another owner throws too when
  there is no conflict, although its insert alone would have been accepted: nothing is inserted.
- Where only the database knows the value, the statement compares it, without another round trip: the `where` does not
  fix it (`||`, `!=`, a range, a calculation, a value of another type), the value is a `with` binding that may be null, or
  it is, or is compared through, a `String` in a column of another [type](goodbql-schema.md#column-types), which may
  compare otherwise than C#. It
  fails as any statement does: **the transaction is over**, and
  [cannot be committed](sessions-and-transactions.md#after-an-error). PostgreSQL logs the failure as an invalid boolean
  (`22P02`), with a text that names the member.
- After a `with` binding has run, a mismatch undoes the block [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic)
  that holds the two commands. Without a block, what the binding wrote stays; in a transaction of the session, the
  transaction can no longer be committed.

## Predicates

From the tightest to the loosest: `.member` and `.Method()`; `!` and unary `-`; `*` `/` `%`; `+` `-`; comparison (with `in`, `is` and
`like`, which do not chain); `&&`; `||`; `??`; `c ? a : b`. Parentheses group.

How far an expression goes is limited, so that the compiler and both databases can run it, in `where`, `select`, assignments,
`order by` and `check` alike (`ORM001`):

- parentheses, `!`, signs, `??`, `?:` and the arguments of a method nest at most 128 deep;
- a chain such as `a && b && c`, `a + b + c` or `a.Trim().Trim()` makes an expression at most 512 levels deep, so about 500
  operations in a row. A longer list of values is written `x in [...]` or passed as a list parameter.

The limits are those of one expression. Repeated `where` clauses are joined by `AND` and not counted together, and SQLite
refuses a statement whose conditions are more than 1000 levels deep.

| Form | Meaning |
| --- | --- |
| `==` `!=` `<` `<=` `>` `>=` | Comparison of members, parameters and literals of compatible types. |
| `a && b`, `a \|\| b`, `!(a)` | Logic. `!` applies to a boolean member, to a call that returns `Bool`, or to parentheses. |
| `x is null`, `x is not null` | Whether a value is missing. `== null` is an error. |
| `x in [1, 2]`, `x not in ids` | Membership in a literal list or in a list parameter. |
| `"text"`, `42`, `1.5`, `true` | Literals. Text takes `\"`, `\\`, `\n`, `\r` and `\t`. |
| `std::now()` | [The instant by the clock of the database](#stdnow), a `DateTime`. |

`where` may be repeated, and every clause applies:

```goql
query posts_to_review(author: String) {
  from p in Post
  where p.status == "draft" || p.status == "review"
  where p.author.email == author && p.deleted_at is null
  select p
}
```

Comparisons with a missing value follow SQL: `p.status != "draft"` does not return a row without a status. This differs from C#.

A condition may navigate references, such as `p.author.email`. A reference that is absent on a row does not drop the row when
another side of `||` matches.

`in` sends a list parameter as one value, so the statement is the same for any number of items. An empty list matches nothing, and
`not in` with an empty list matches everything.

### Literals of `Uuid`, dates, times and JSON

A text is a `Uuid`, a date, a time or a JSON document where the other side of a comparison, or the member it is stored in, has that type:

```goql
query recent_orders() {
  from o in Order
  where o.placed_at >= "2024-03-01T00:00:00-03:00" && o.due in ["2024-03-05", "2024-03-06"]
  where o.customer.id != "0f8fad5b-d9cb-469f-a165-70867728950e"
  select o
}
```

| Type | Written as | Other text |
| --- | --- | --- |
| `Uuid` | 32 hexadecimal digits, in any case, with or without hyphens or braces: `"0f8fad5b-d9cb-469f-a165-70867728950e"` | `ORM270` |
| `DateTime` | ISO 8601 **with** an offset: `"2024-01-31T13:45:00Z"`, `"2024-01-31 10:45:00.5-03:00"` | `ORM271` |
| `LocalDateTime` | ISO 8601 **without** an offset: `"2024-01-31T13:45:00"` | `ORM272` |
| `Date` | `"yyyy-MM-dd"` | `ORM273` |
| `Time` | `"HH:mm"` or `"HH:mm:ss"`, with up to seven decimals | `ORM274` |
| `Json`, `JsonText` | A JSON document, with `\"` before each of its quotes: `"{\"name\": \"Ada\"}"` | `ORM290` |

The text is checked when the project is built, and a custom scalar takes the literals of its type. The value is bound as a
parameter of the type would be, so it finds the rows that a parameter wrote and the other way around, on both databases. A fraction of
a second is kept to the microsecond, and a `DateTime` is the instant it says, whatever its offset.

It works in every comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`, `in`, `not in`), in `c ? a : b` and `??`, and in the values of
`insert` and `update`. A `JsonText` has no comparison, so a text compared with one is `ORM041` whatever it says.

A JSON document is any JSON value, such as `"[1, 2]"`, `"true"` or `"\"text\""`. Its backslashes are those of GoodbQL first: the
JSON escape `\n` is written `\\n`. A `Json` refuses what `jsonb` cannot hold: `\u0000`, half of a surrogate pair, and a number with more than 131072
digits before the point or 16383 after it, once its exponent has moved the point (`1e131072`, `1e-16384`). A zero has no
digits before the point, so `0e1000000` is taken; its decimals count, and no exponent goes beyond 1073741823. A
`JsonText` keeps any number. A `Json` is compared
as a parameter with the same text is: PostgreSQL compares documents, so the order of keys and the spaces do not count, and
SQLite compares the texts.

A value that an `insert` or an `update` assigns directly, not computed, is refused with the codes of the
[schema](goodbql-schema.md): `ORM046` for a `DateTime`, `ORM050` for a `LocalDateTime`, `ORM058` for the others, a JSON document included. Two literals
compared with each other are texts.

### `std::now()`

`std::now()` is the instant by the clock of the database, compared and computed with as a `DateTime`:

```goql
query expired_sessions() {
  from s in Session
  where s.expires_at < std::now()
  select s
}

mutation close_expired() {
  update Session s
  where s.expires_at < std::now()
  set { s.closed_at = std::now() }
}
```

It goes where a `DateTime` goes: `where`, a computed value such as `s.closed_at ?? std::now()`, and an assignment. An
assignment of `std::now()` alone also takes a `String`, as [Values The Schema Fills](goodbql-schema.md#datetime) says. It
is no `LocalDateTime` (`ORM048`), `Date` or `Time`, it takes no arithmetic, and a `@check` does not read it: SQLite takes no
clock in a constraint. As any condition, one must read a member of the row (`ORM071`).

The two databases agree within a statement and not within a transaction:

| Two `std::now()` in | PostgreSQL | SQLite |
| --- | --- | --- |
| One statement, on every row | The same instant | The same instant |
| Two statements of one transaction, such as the commands of an [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic) block | The same instant: that at which the transaction began | Each statement reads the clock again |
| Two transactions | Each has its own | Each has its own |

So on PostgreSQL, inside a long transaction, `std::now()` stays behind: a row that was written with a later time of the
application, or committed by others since the transaction began, can be after it. SQLite's clock stops at the millisecond
while a `DateTime` holds microseconds, so a value written less than a millisecond before can also be after `std::now()`.
Do not rely on `==` with `std::now()`.

The clock is that of the database: the machine of the server for PostgreSQL, the process itself for SQLite. The time zone
of the session changes nothing, because a `DateTime` is an instant.

## Arithmetic

`+ - * / %` and unary `-` work on numbers, in `where`, in the members of `select { … }`, in `order by` and on the right side of an
assignment. A `check` constraint computes too, with [its own limits](goodbql-schema.md#check-constraints). The result type is the one C# would give:

| Operands | Result |
| --- | --- |
| `Byte`, `Short`, `Int` with each other | `Int` |
| `Long` with `Byte` … `Long` | `Long` |
| `Float` with `Byte` … `Float` | `Float` |
| `Double` with `Byte` … `Double` | `Double` |
| `Decimal` with `Byte` … `Long` or `Decimal` | `Decimal` |
| `Decimal` with `Float` or `Double` | build error, in arithmetic and in comparisons |
| `Char`, `Bool`, `Uuid`, dates, times, JSON | build error |

- Unary `-` gives `Int` for `Byte`, `Short` and `Int`, and the operand's type otherwise.
- A number literal takes the type of the other side when its value fits; otherwise a whole number is an `Int`, `Long` or `Decimal`, and a
  number with a fraction a `Double`.
- Integer division truncates towards zero, and `%` takes the sign of the dividend. A zero divisor of an integer, written or computed from literals (`1 - 1`), or a literal one of a `Decimal`, is a
  build error. `%` of a `Float` or `Double` is a build error.

### Computations over literals

A computation of whole numbers alone has to stay in the type it is computed in, as C# requires (CS0220): otherwise it is a
build error, `ORM065` in a unit and `ORM132` in a `check`. That holds for every step and for a sign, so both
`2000000000 * 2` and `-(-2147483647 - 1)` are refused where they are computed as an `Int`. The type is that of the
computation: with a `Long` member `big`, `big < 2000000000 * 2` is computed as a `Long`, and beside a `Double` member
`d < 2000000000 * 2` is computed as a `Double`, so both are accepted. In a `check`, a step of whole numbers that fits
its type stays in it: in `d < 1000000000 * 2 * 2` the first product is an `Int`, the second is computed from it, and the
check is refused. Write `2.0` to compute in a `Double`.

No suffix writes a `Long`. A whole number beyond `Int` is one, so write the result (`4000000000`) where a `Long` is taken,
such as in a member of `select { … }` or beside a `Long` member. An `Int` cannot hold it at all. No whole type is wider
than `Long`.

### Decimal

Both databases give the same digits. `+ - * %` are exact, and `/` is rounded to 12 decimal places, half away from zero. A computed value
that is stored or returned is rounded, only when it is longer, to the 28 significant digits a `decimal` holds. SQLite computes with
functions the provider registers on every connection (`goodb_decimal_*`), so SQL run by another tool on the same file does not have them.

A whole number compared with a `Decimal` is compared exactly, as in C#: `a.n == x` with `x = 1.0000000000000000001` is false for `n = 1`.
A whole number compared with a `Float` or a `Double` is converted to it first, as in C#: `a.n == x` with a `Float` `x = 16777216` is
true for `n = 16777217`. SQLite has no single precision, so the provider registers the function `goodb_single` for it; a `check` that
compares an `Int` or a `Long` column with a `Float` uses it, and another tool writing to such a table needs it too.

A `check`, `min`, `max`, `range` or `one_of` of the schema that makes such a comparison now writes the conversion in its definition, so the
next `EnsureCreated` or migration that creates it writes it. A constraint that exists stays as it is until you replace it,
with a `sql` block of a migration.

On SQLite, an equality or `in` with an integer column still uses the column's index; `<`, `<=`, `>`, `>=` between an integer column and a
`Decimal` do not.

### Where The Databases Differ

| Case | PostgreSQL | SQLite |
| --- | --- | --- |
| Integer beyond the range of its type | The statement fails, for a `Byte` too, which is a `smallint`. | Stored or computed in 64 bits; reading it as the member's type fails. |
| Integer or real divided by zero | The statement fails. | NULL: a `where` drops the row, a required column refuses it, an optional one stores it, and a required selected value fails to read. |
| `Decimal` divided by zero | The statement fails. | The statement fails. |
| `Float` | Single precision. | Double precision: the last digits can differ. |
| Writing a `Float` or `Double` NaN | Stored. | The call throws. |
| Writing text with a NUL character | The call throws. | Stored. |
| Writing text with an unpaired surrogate | The call throws. | Stored with U+FFFD in its place, without an error. |
| `-0.0` in a `Float` or `Double` | Read back as written. | Read back as `0.0`. |
| Scale of a `Decimal` | Kept: `1.50` is read back as `1.50`. | Not kept: `1.50` is read back as `1.5`, and `100` as `100.0`. The values are equal. |

## Text

| Form | Meaning |
| --- | --- |
| `a + b` | Concatenation of `String` and `Char`, at least one a `String`. |
| `s.Contains(x)`, `s.StartsWith(x)`, `s.EndsWith(x)` | `x` taken literally, case-sensitive. An empty `x` matches every text that is not missing. |
| `s like "a%_"` | A **literal** pattern, case-sensitive: `%` is any run, `_` one character, `\\%`, `\\_`, `\\\\` are themselves. A parameter is a build error. |
| `s.ToLower()`, `s.ToUpper()` | SQLite changes ASCII letters only (warning `ORM066`); PostgreSQL follows the collation of the database. |
| `s.Trim()` | Removes what C# `char.IsWhiteSpace` accepts. |
| `s.Length` | An `Int` counting code points, not the UTF-16 units of C#. |

Concatenation follows SQL: if **either side is missing, the result is missing**. C# would treat it as empty text. Write
`(u.nickname ?? "") + u.name` to get that.

## Choices

`c ? a : b` takes a `Bool` condition and two values of one type, or numbers of which one converts implicitly to the other. A missing
condition takes `b`. `a ?? b` gives `a`, or `b` when `a` is missing; `a` must be able to be missing unless it is a `String`. It is also
written in a [check and a policy](goodbql-schema.md#check-constraints), and `a.x ??= b` assigns it
([below](#assigning-only-what-is-missing)).

## Optional Filters

A clause that depends on an `optional` parameter says so with `when`:

```goql
query search_posts(status: String, author: optional String, title: optional String) {
  from p in Post
  where p.status == status
  where p.author.email == author when author
  where p.title == title || p.status == title when title
  select p
}
```

The clause is part of the command only when the caller supplied the value, and then as a whole. `when` takes one optional parameter, or
several joined by `&&`. It asks whether the value was supplied: `when flag` on an `optional Bool` also applies for `false`.

An optional parameter used in a clause whose `when` does not name it is an error that shows the clause to write (`ORM061`). The SQL is
assembled from pieces fixed at build time.

## Paging

```goql
query user_page(offset: Int, size: Int) {
  from u in User
  order by u.email
  skip offset
  take size
  select u
}
```

`skip` and `take` accept an integer literal or parameter, and may take a `when` like `where` does. A negative literal is a build error
(`ORM068`); a negative argument throws `ArgumentOutOfRangeException`. Without `order by` the page is not deterministic (`ORM067`,
a warning).

In a result with collections or queries in parentheses, the page counts root rows and is chosen before the children are read, so
only the children of the page's rows are read.

To fetch a page of rows together with the total count in one statement and one snapshot of the database, omit `from` and select
both in one object:

```goql
query order_page(customer: Uuid, offset: Int, size: Int) {
  select {
    items = (
      from o in Order
      where o.customer.id == customer
      order by o.day descending
      skip offset
      take size
      select o { id, total }
    ),
    total = (from o in Order where o.customer.id == customer select o).Count()
  }
}
```

The method returns `ValueTask<OrderPageResult>` (see [Several Results Without `from`](#several-results-without-from)).

## Row Locks

A query can lock the rows that it reads until its transaction ends. PostgreSQL only.

```goql
query take_jobs(count: Int) {
  from j in Job
  where j.taken_on is null
  order by j.id
  take count
  for update skip locked
  select j
}
```

The clause stands after `take` and before `select`, once in a query. It is `for update`, `for no key update`, `for share` or
`for key share`, followed by nothing, `skip locked` or `nowait`. Its words are not reserved: a member or a parameter may be
called `share` or `of`.

| Strength | For |
| --- | --- |
| `for update` | A row that will be deleted, or whose key will change. It also makes an insert of a row that refers to it wait. |
| `for no key update` | A row that will be updated. Others can still insert rows that refer to it. |
| `for share` | A row that must not change while it is read. Others can read it with `for share` too. |
| `for key share` | A row that must stay and keep its key. Others can update its other columns. |

**Which rows.** Only those of the entity of `from`. What navigations and joins read, and the collections read beside a row, are
not locked. `for update of a` locks the row of a `join` instead, and `of c, w` those of both. The row of a `left join` cannot
be locked (`ORM493`). With `take` and collections, the rows of the page are locked.

**A transaction is needed.** Outside one the lock would end with the statement, so the method throws
`InvalidOperationException` before anything is sent. So does a stream that is read after its transaction ended. A
transaction that was given to the session with its connection counts as well.

```csharp
await using var transaction = await session.BeginTransactionAsync();

foreach (var job in await session.TakeJobs(10))
{
    // … mark it as taken, in the same transaction
}

await transaction.CommitAsync();
```

**What PostgreSQL does.**

- Without `skip locked` or `nowait`, the query waits for the transaction that holds a row.
- `nowait` fails with the `PostgresException` of the driver, `SqlState` `55P03`, and the transaction can only be rolled back.
- `skip locked` leaves out the rows that others hold, so it gives an incomplete view of the table **on purpose**: use it for a
  queue, not for a report.
- At `read committed`, a query with `order by` and a lock can return rows out of order: it sorts them, then waits for a lock
  and reads the row as it is by then.
- A collection read beside a locked row is read as of the start of the statement.
- The role needs the `UPDATE` privilege, and with row level security the rows must also pass the policies of `update`; the
  others are not returned. `for share` and `for key share` ask the same.

**SQLite** has no row lock: the method throws `NotSupportedException` there. A project that references the SQLite provider and
not the PostgreSQL one does not build (`ORM494`). The build reads only the references, so a project with both providers, or
with neither, builds.

**Not with** `select distinct`, an aggregate (`Any`, `All`, `Count`, `Sum`, `Average`, `Min`, `Max`), `skip` (PostgreSQL would
also lock the rows that it passes over), a clause after `take` (all `ORM491`), a query in parentheses or a mutation
(`ORM492`). How many values a [column holds](goodbql-schema.md#collections-of-values) (`j.tags.Count()`) is no aggregate, and may be asked.

## Shape Query

A shape selects an object with its relationships, in one round trip. Braces after a reference or a collection choose its members:

```goql
query article_with_tags(id: Uuid) {
  from a in Article
  where a.id == id
  select a {
    title,
    writer: { name },
    tags: { id, label, owner: { name } }
  }
}
```

The result is a tree of immutable records: `Writer` is a nested record, nullable when the reference is optional, and `Tags` is a
collection of the [kind it was declared with](goodbql-schema.md#collections), empty when there are no elements. A shape of a `Set`
has to select the key of its elements. Every value reads exactly as it does through the entity.

- The elements of a `List` come in its `order`; those of the other collections in no particular order.
- A shape is nested at most 32 deep, a member path such as `a.writer.name` has at most 32 members after the alias, and
  the type name after `into` has at most 32 parts after the first (`ORM001`).
- An element can select references at any depth, but not another collection (`ORM037`).
- The collection's entity needs one reference back to the owner, such as `Tag.article`: without any (`ORM038`) or with several
  (`ORM039`), its elements cannot be told unless the collection says so with
  [`owner:`](goodbql-schema.md#owner).

A composition such as `select { title = a.title, editor = a.editor.name }` reads through references too. When `editor` is optional, the
member is null for a row without one, so a record named in `into` has to declare it as nullable.

### One Member Instead Of An Object

A collection can give one member of its elements, without a record around it. Where `Article` has `tags: Bag<Tag>`:

```goql
query article_labels(id: Uuid) {
  from a in Article
  where a.id == id
  select a { id, tags: label }
}
```

The name before the colon is the collection, and the one after it the member. Over a `List` or a `Bag`, `Tags` is an
`IReadOnlyList` of the values, and over a `Map` an `IReadOnlyDictionary` from the key to the value. The member is a value member, or the id of a single reference (`owner.id`); an optional one gives optional values. An
object, a collection or a longer path is `ORM304`. A `Set` takes only the member that is its whole key, such as `tags: id`,
which gives an `IReadOnlySet` of the ids.

## Let

`let name = value` names a value that every later clause, and the result, can read. A value read more than once is computed once.
`let` of a collection or of a query in parentheses names the query, which is read where it is used.

```goql
query spent_within_limit() {
  from c in Customer
  let spent = c.orders.Sum(o => o.total)
  where spent <= c.limit
  order by spent descending, c.id
  select { name = c.name, left = c.limit - spent }
}
```

## Queries In Parentheses

A query in parentheses reads a collection of a row (`c.orders`) or an entity (`Order`). It can be a member of the result, with its
own `where`, `order by`, `skip`, `take` and `distinct`, read in the same round trip:

```goql
query recent_orders() {
  from c in Customer
  order by c.id
  select {
    name = c.name,
    recent = (from o in c.orders order by o.day descending take 3 select { o.id, o.day }),
    codes = (from o in c.orders order by o.code select distinct o.code)
  }
}
```

It may use the names of the query around it; the reverse is not possible. It selects members (`{ o.id }` or `{ n = value }`), a shape
(`o { id }`) or one value (`o.code`), and takes no `when`. A collection inside a collection is not supported (`ORM037`).

A `List` is read in its order. An `order by` of the query goes first and the order of the list breaks its ties, so a `take` picks
the same rows every time; `distinct` results are ordered only by what they select. A query in parentheses over a `Map` gives a
list in no stated order: only a shape gives a dictionary.

Queries in parentheses and aggregates nest at most 8 deep, a `let` is made of another at most 32 deep, and clauses follow a page
at most 32 times.

## Aggregates

`Any`, `All`, `Count`, `Sum`, `Average`, `Min` and `Max` take a collection of a row, a query in parentheses or a `let` of one, in
any clause. A lambda names the row (`c.orders.Sum(o => o.total)`). `Count` and `Any` need none; `All` needs one; the others need one
unless the query selects a single value. A filter through them never repeats the rows of the outer query.

| Method | Type | Of no rows |
|---|---|---|
| `Any`, `All` | `Bool` | false, true |
| `Count` | `Int` | 0 |
| `Sum` | `Int` for `Byte`, `Short` and `Int`; otherwise the type of the values | 0 |
| `Average` | `Double` for whole numbers; otherwise the type of the values | null |
| `Min`, `Max` | the type of the values: numbers, texts, dates and times | null |

A `Decimal` sum, minimum and maximum are exact on both databases, and an average is rounded to 12 places, half away from zero. A sum
that does not fit its type fails.

## Joins

```goql
query priced_orders() {
  from o in Order
  left join p in Product on o.code == p.code
  order by o.id
  select { id = o.id, price = p?.price }
}
```

The `on` condition compares a member of the joined row with names read before it. The alias of a `left join` may have no row, so its
members are read with `?.` (`ORM141`), and `?.` is written nowhere else (`ORM142`). `where p is null` keeps the rows without a
match. Its collections are written the same way, as in `(from l in p?.lines select l.id)`, and are empty where there is no row. Select the members of a joined row; the row as a whole is not selected.

Not supported yet, and reported as such (`ORM140`): grouping, windows, traversal, a second `from`, a list parameter or a collection
as the source of the outer query. A mutation reads no collection (`ORM140`, or `ORM065` for one named alone); `let` and `join` are syntax errors there (`ORM001`),
as is every form of this section in a `check`.

## Into A Type Of Your Own

A composition may build a type you declare, such as a record of your application layer:

```goql
query article_feed(id: Uuid) {
  from a in Article
  where a.id == id
  select { headline = a.title, authorName = a.writer.name } into MyApp.ArticleFeedDto
}
```

```csharp
public sealed record ArticleFeedDto(string AuthorName, string Headline);
```

The members are matched to the constructor parameters **by name**, not by position: the generated code is
`new ArticleFeedDto(Headline: ..., AuthorName: ...)`. The name of a parameter is the member's name in PascalCase (`last_name`
fills `LastName`), so a class whose constructor parameters are camelCase does not match. A member whose name the constructor
does not have (`CS1739`), a required parameter that no member fills (`CS7036`) and a wrong type (`CS1503`) are C# build errors
on the generated call.

### A Shape And Its Objects

The root of a shape, and each nested object, to-one or to-many, may name the type that it builds, after its `}`:

```goql
query order(id: Uuid) {
  from o in Order
  where o.id == id
  select o {
    id,
    customer: { id, name } into Domain.Customer,
    items: { id, quantity } into Domain.OrderItem
  } into Domain.Order
}
```

```csharp
public sealed record Customer(Guid Id, string Name);

public sealed record OrderItem(Guid Id, int Quantity);

public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
```

- Each `into` stands alone. A nested object without it keeps its generated record, and an `into` on a nested object asks none
  of the root, nor the reverse. The record of the root or of a node names the type of the user by that type.
- The constructor is called with named arguments, as after a composition, and the types need no interface and no reference to
  Goodb. The SQL is that of the shape without `into`.
- An optional reference without a row gives `null`, so the parameter it fills has to take it.
- A collection keeps the kind it was declared with: `IReadOnlySet`, `IReadOnlyList` or `IReadOnlyDictionary` of your type.
- **A `Set` compares your type by the key of its elements**, which the shape has to select: by the properties named as the
  members of the key (`Id`; for a key that holds a reference, `Owner.Id`), not by the `Equals` of the type. A type without
  such a property is a C# error (`CS0117`). Classes, records and structs work.

A query in parentheses names the type of its rows in the same way, after its shape or its composition:

```goql
select {
  recent = (from o in c.orders order by o.day descending take 3 select o { id, total } into Domain.OrderSummary)
}
```

A query of a group takes `into` as any other. `returning` takes no shape and no `into`.

`into` follows a shape or a composition. After a `select` of an entity, of members (`{ a.id, a.title }`) or of a value it is
`ORM059`; after one member of a collection (`tags: label into T`), whose elements are values, `ORM400`; and in a query in
parentheses whose rows are no member of the result, such as the source of a `Count`, `ORM401`.

A member called `into` that follows a nested shape needs the comma: `writer: { name }, into`.

## Mutation

```goql
mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

Mutations support `insert`, `update`, and `delete`. Assignment uses a single `=` inside insert and set bodies.

The right side may be computed. In `set`, it may read members of the row being changed (not through a reference), and `+=` and `-=` add to
and subtract from the stored value:

```goql
mutation take_stock(id: Uuid, n: Int) {
  update Product p
  where p.id == id && p.stock >= n
  set {
    p.stock -= n
    p.sold = p.sold + n
  }
}
```

The computation happens in the database, so no read comes first and concurrent commands do not lose each other's changes. A computed value
must convert implicitly to the member, as in C#, and must not be able to be missing when the member is required. `+=` also appends text. A
missing stored value stays missing. An `insert` has no stored row, so it takes computations over parameters and literals only.

The `where` of an `update` or `delete` takes the same predicates as a query, including references:

```goql
mutation archive_posts_of(email: String) {
  update Post p
  where p.author.email == email && p.status != "archived"
  set { p.status = "archived" }
}
```

A mutation takes no `optional` parameter (`ORM062`): leaving a filter out would widen the rows it changes.

A write that a database would refuse is a build error: an empty `insert` or `set` block (`ORM059`), a member assigned
twice (`ORM028`), a function of the standard library other than `std::now()` (`ORM065`, wherever it is written), and an `insert` that leaves out a required member or
reference (`ORM026`). Required means not marked `?` and not filled by the schema. The build knows only what the schema
declares, so write there what an existing database fills: `@generated` for a key, `@default` for a value.

## Assigning Only What Is Missing

`??=` writes a value where none is stored, and leaves the one that is:

```goql
mutation touch_lease(id: Uuid, note: String?) {
  update Lease l where l.id == id
  set { l.touched_at ??= std::now(), l.note ??= note ?? "none" }
}
```

`a.x ??= b` is `a.x = a.x ?? b`, with the same rules, types and SQL; `b` is all that follows, a `? :` included. It goes
in `set`, in `else update` (and `update … matched by`) and in the data statements of migrations, and not in an `insert` or an
`overwrite`. The member on the left may be missing, or is a `String`. A reference, an item of a `Map` and a collection
take none, and `??= null` is refused.

- The row counts as updated, and its `@concurrency` member counts, even where each value was already there.
- In an upsert the left side is the stored row, not the one that the `insert` proposes.
- It is one statement, so two that run at the same time do not overwrite one another.

## Writing A Missing Value

A parameter written `name: Type?` may have no value, and `null` is that value where one is assigned:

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

The C# parameter is `DateOnly?`, `string?` and so on, with no default: the caller always says it. It takes a value type or the
key of an entity (`seat: Seat?` is a `SeatKey?`), and no `List`, `Set`, `Bag` or `Map` (`ORM333`). It is not
`optional name: Type`, which leaves a filter out; writing both is an error.

`null` is also a branch of a `? :` that is itself the value assigned, in the same places, nested ones included. Its type is that
of the member and of the other branch:

```goql
mutation lock(id: Uuid, keep: Bool, until: DateTime) {
  update Account a where a.id == id
  set { a.locked_until = keep ? until : null }
}
```

Both branches `null` is refused. In a condition, a comparison, a selection or under another operator (`??`, `+`), `null` is
`ORM001`, and a required member refuses such a value as it refuses `null` (`ORM065`). A reference to a composite key takes a
whole key, which a `? :` is not.

`null` is written in `insert`, `set`, `overwrite`, `else update` and a data statement of a migration. It goes,
as a `Type?` parameter does, to an optional member or an optional reference, all columns of its own for a composite one; a
member that a reference shares is not written. Assigning either to a required member is a build error (`ORM065`); a collection
of values is always required, and holds nothing as an empty collection. A `@default` member is written as missing, not as the
default: only leaving it out gives the default.

A `Type?` parameter is used as an optional member is: on the left of `??`, in arithmetic and text, in a selected value, as an
argument of a [function](#functions-of-the-database) that takes a missing value, and in `is null` and `is not null`. While it
may be missing it is not compared or searched for (`==`, `<`, `in`, `like`, `Contains`, the key of `map[key]`), it is no condition of its own, and
`skip` and `take` do not take it (`ORM065`). For a filter that is left out without a value, declare `optional` and write
[`when`](#optional-filters).

## Values The Schema Fills

```goql
entity Order {
  id: Long @primary @generated;
  created_at: DateTime @default(std::now());
  status: String @default("open");
  version: Int @concurrency;
  total: Decimal;
}
```

| Member | Who writes it | May a command assign it? |
| --- | --- | --- |
| `@generated` | The database, at the insert | Only with `overwrite`, in an `insert` |
| `@default(value)` | Goodb, in the SQL of an `insert` that leaves it out | Yes, with a plain assignment |
| `@concurrency` | Goodb: 0 at the insert, `+ 1` in every `update` | Only with `overwrite`, in an `insert`; it is read and compared anywhere |
| [the `index` of a `List`](goodbql-schema.md#list-with-an-index) | The statement of an `insert` that leaves it out: the next position of the owner | Yes, with a plain assignment |

A `@default(session::name)` is such a default, also on a member of a
[key of several members](multi-tenancy.md#the-tenant-in-the-key): the `insert` still returns the whole key.

```goql
mutation place_order(total: Decimal) {
  insert Order o { o.total = total }
  returning o
}
```

`returning`, and a `with` binding, give what was filled. The XML documentation of the generated method names what the
command did not write: "Filled by the database: `id`. Filled by the schema: `created_at` = now, `status` = "open",
`version` = 0."

- An `insert` assigns at least one member, also when the schema could fill all of them (`ORM059`).
- A default stands for a member that is **left out**. An optional member that is assigned a
  [missing value](#writing-a-missing-value), `null` or a `Type?` parameter without a value, is stored as missing.
- Every [`std::now()`](#stdnow) of one statement is the same instant.
- A plain assignment to a `@generated` or `@concurrency` member is `ORM158`.

### Writing Over A Filled Value

An import carries the keys and versions that the rows already have:

```goql
mutation import_order(id: Long, total: Decimal, version: Int) {
  insert Order o {
    overwrite o.id = id
    overwrite o.version = version
    o.total = total
  }
}
```

`overwrite` stands in an `insert`, over a `@generated` or `@concurrency` member, and nowhere else (`ORM159`).

On PostgreSQL, a key that was written does **not** move the sequence of the column, so a later insert can draw the same key
and fail with a unique violation (`23505`). After an import, move the sequence once:

```sql
SELECT setval(pg_get_serial_sequence('"app"."order"', 'id'), (SELECT max("id") FROM "app"."order"));
```

SQLite goes on from the greatest key it has seen, and needs nothing.

## Returning

Without `returning`, every write command — plain `insert`, `update`, `delete`, list `insert`, `else discard`, `else update`, and `else update … if` — returns `ValueTask<int>`, the number of rows written (`1` for a plain `insert`, `1` or `0` when a conflict discards or a condition refuses). Its SQL has no `RETURNING`, so PostgreSQL asks a plain `insert` (without `else`) for no `SELECT` privilege and applies no `SELECT` policy to the new row.

To read back a `@generated` key or any columns, write `returning`:

```goql
mutation create_user_id(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
  returning u.id
}
```

- `returning u` returns the entity.
- `returning u.id` returns a scalar.
- `returning { u.id, u.email }` returns a projection.

In a `with` binding, an `insert` without `returning` still binds the primary key of the written row (`p.author = u`).

On an `update`, a `delete`, `else discard`, or `else update … if` (without `else keep`), the row may not be there:

- With `returning`, the method returns a nullable result, and `null` means that no row matched: `User?`, a nullable projection, or the member
  (`Guid?`). Not finding the row is an ordinary result, so the call does not fail and a transaction of the caller can commit.
- `returning u.nickname` of an optional member is a build error (`ORM150`), because `null` would not say whether the row was
  there. Write `returning { u.nickname }`.
- When several rows match, all of them change, and the method returns the first one the database sends, which is not a
  chosen one.

An `insert` with `returning`, without `else`, with `else keep`, or with an unconditional `else update`, always gives a row, so its result is not nullable.

## Functions Of The Database

A [declared function](goodbql-schema.md#functions-of-the-database) is called by its name in its module, and as
`module.name` from another (`module::name` is `ORM105`). A call is an expression of the declared type, anywhere an expression is: `where`, `select`,
`order by`, `let`, `join … on`, aggregates, shapes, the values of an `insert` or an `update`, and as an argument of another
call.

```goql
query by_name(name: String) {
  from u in User
  where unaccent(u.name) == unaccent(name)
  order by unaccent(u.name)
  select { u.id, plain = unaccent(u.name) }
}
```

An argument is converted to the type of its parameter as C# converts without a cast, and one that can be null goes only to a
parameter with `?` (`ORM373`). Values of the caller are bound, never written into the SQL.

A query can also select calls without `from`, and gives one row: `select f(…)` gives the value, and `select { a = f(…), … }` a
record `{Unit}Result`. Its method returns a `ValueTask`, as that of every query without `from`: see
[Several Results Without `from`](#several-results-without-from). A function is declared to give one value. One that gives
several rows in the database (`RETURNS SETOF`), or none, makes such a query throw `InvalidOperationException`: read its rows
with a [statement of your own](#sql-of-your-own).

```goql
query next_number(seq: String) {
  select next_number_of(seq)
}
```

In a query over rows, how many times the database calls a function is for it to decide, so one that gives another result each
time, as the next number of a sequence, may give one number for all the rows on one database and one for each on the other. Call
it in an `insert`, or in a query without `from`.

A parameter or a result may name the PostgreSQL type of its value, so that a column of that type is passed as it is and
everything else is cast to it: see [column types of a function](goodbql-schema.md#column-types-of-a-function).

A `@check` does not call a function (`ORM374`): the database asks there that it give the same result every time, which
the declaration does not say. A `@default` may call one, with literals as arguments: see
[a default that a function gives](goodbql-schema.md#a-default-that-a-function-gives).

## Collections Of Values

[A collection of values](goodbql-schema.md#collections-of-values) is a column, and these statements read, write and search it.
`Set<V>`, `List<V>`, `Bag<V>` and `Map<K, V>` are also types of a parameter, with the C# types of the member.

```goql
mutation retag(id: Long, tags: Set<String>, tag: String, language: String, title: String) {
  update Product p where p.id == id set {
    p.tags += tag
    p.titles[language] = title
  }
}

query tagged(tag: String) {
  from p in Product
  where p.tags.Contains(tag) && p.titles.ContainsKey("en")
  select p { id, tags, images = p.images.Count() }
}
```

**Writing.** Each statement computes the new value from the stored one, so two that run at once keep the items of both.

| Written | Does |
| --- | --- |
| `p.tags = tags` | writes the whole collection, from a parameter of the same kind and types |
| `p.tags += x` | a `Set` adds what is not there; a `List` or a `Bag` appends. `x` is one value or a parameter of the collection type |
| `p.tags -= x` | removes every item equal to `x`, or to one of the items of `x` |
| `p.titles[key] = value` | sets one item of a `Map` |
| `p.titles -= key` | removes one item of a `Map`, whether or not it was there |

An `insert` that leaves the member out writes an empty collection. One statement assigns a member once.

**Searching.** `p.tags.Contains(x)` and `x in p.tags` are the same, on a `Set`, a `List` and a `Bag`; `p.titles.ContainsKey(k)`
asks a `Map`; `Count()` counts items or entries. Collections are not compared with `==`, sorted by or grouped by.

On PostgreSQL the searches are `@>` and `?`, which a GIN index serves ([indexes](goodbql-schema.md#indexes)):

```goodbql
@postgres::index(tags, using: "gin")
@postgres::index(titles, using: "gin")
entity Product {
  id: Int @primary;
  tags: Set<String>;
  titles: Map<String, String>;
}
```

A collection [read from an entity](goodbql-schema.md#read-from-an-entity) is read and searched the same way, and is written
through that entity.

### One Item Of A Map

`map[key]` is the item of the key, in `select`, `where` and `let`. There may be none, so it is **always optional**:

```goql
query titled(locale: String) {
  from p in Product
  let title = p.titles[locale]
  where title is not null
  select p { id, title = title }
}
```

- The key is any expression of the type of the key of the map. A literal of another type does not build.
- In a map of values the item is the value. In a [map of entities](goodbql-schema.md#collections) it is the entity:
  `p.titles[locale]?.text`, `title = p.titles[locale] { text }` in a shape, or the whole of it.
- The optional rules apply: `?.` reaches a member, and `is null` or `is not null` asks whether there is an item.
- An item of a map of entities is read with a join on the owner and the key, which the index of the unique key serves. Naming
  the same item more than once reads it once.
- Only a `Map` has items by key. A `List`, a `Set` and a `Bag` refuse `[…]` (`ORM405`): the position of an element of a `List`
  would be ambiguous, since its index may have holes.

## Collections With A Table Of Their Own

[A collection with `table`](goodbql-schema.md#collections-with-a-table-of-their-own) is written with the spellings above: `=`,
`+=`, `-=`, `p.titles[key] = value` and `p.titles -= key`. A `record` and the collections of it are types of a parameter.

```goql
mutation move_in(id: Long, address: Address) {
  update Customer c where c.id == id set { c.addresses += address }
}

query living_at(zip: String) {
  from c in Customer
  where c.addresses.Any(a => a.zip == zip)
  select c { id, addresses: { street, zip } }
}
```

- A command that changes such a table runs several statements in **one transaction**: its own, or that of the session or of
  the block [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic) that holds it. The first locks the rows of the
  owner, so that two appends to one `List` both stay. On PostgreSQL the statements over the items of all the owners are one
  round trip.
- `=` deletes the items that are not in the new collection and inserts or updates the rest.
- Two keys of a `Map` that are stored as one (a date and time or a time of day, to the microsecond) throw before anything is
  written.
- `+=` adds what a `Set` does not have and appends to a `List` after its highest position. `-=` removes every equal item, all
  members of a `record` compared; the positions keep their gap.
- When the owner has `@concurrency`, the command adds 1 to its version, whether or not an item changed.
- The result of an `update` is the number of rows of the owner that it matched.
- The key of an owner that has items cannot change: the foreign key of the items refuses it, as that of a reference does.
- An `insert` may assign a whole collection, and leaves empty what it does not assign. `+=`, `-=`, `[key]` and `else update`
  with such an assignment fail the build.
- `Any`, `All`, `Count`, `Contains`, `in` and `ContainsKey` read the rows of the owner. In the lambda, `a` is the value, or the
  item of a `record` with its members.

## Upsert (`matched by … else`)

A write by a key comes from one of two sides: an `insert` that may meet a row, or an `update` that may meet none. The
command says what is tried, `matched by` how a row is recognised, and `else` what happens otherwise:

```goodbql
# An insert that may meet a row: count the visit and keep the first one.
mutation visit_page(id: Int, path: String, at: DateTime) {
  insert Page p matched by p.path {
    p.id = id
    p.path = path
    p.first_visit = at
    p.last_visit = at
    p.visits = 1
  } else update same except p.first_visit {
    p.visits += 1
  }
  returning p
}

# Only what is newer; otherwise the stored row comes back untouched.
mutation record_reading(id: Int, seen_at: DateTime, value: Decimal) {
  insert Reading r matched by r.id {
    r.id = id
    r.seen_at = seen_at
    r.value = value
  } else update same if r.seen_at <= seen_at
    else keep
  returning r
}

# An update that may meet none.
mutation touch_page(id: Int, path: String, at: DateTime) {
  update Page p matched by p.path == path {
    p.last_visit = at
    p.visits += 1
  } else insert same {
    p.id = id
    p.first_visit = at
    p.visits = 1
  }
  returning p
}
```

Both sides compile to **one statement** (`INSERT … ON CONFLICT … DO UPDATE` / `DO NOTHING`), atomic, in one round trip —
never an `update` followed by an `insert` — so two sessions over the same key do not lose each other's changes or race
between statements. Nothing is read before the write.

With a second `unique` constraint, two sessions that insert the **same new row** together can fail on PostgreSQL with a
unique violation (`23505`) on the other key, because `ON CONFLICT` watches only the key `matched by` names. Run the call
again: the row is there by then, and the call succeeds. Inside a transaction of yours, dispose it and run the whole unit
of work again. Goodb does not retry by itself. `insert … { … } else discard`, without `matched by`, watches every key.

### What may meet a row (`insert … matched by … else`)

- **Key (`matched by`)**: names the primary key, one `@unique` constraint, or the members of a
  [partial unique index](goodbql-schema.md#partial-unique-indexes), in any order; a reference stands for its foreign key
  (`ORM090`). `matched by` is written also for the primary key. Only `else discard` goes without it, and then means any
  unique key; `else keep` or `else update` without `matched by`, and `matched by` without `else`, are `ORM590`.
- **`where` after `matched by`**: picks between two partial unique indexes over the same members (`ORM512`). It matches
  the condition of the index (`ORM511`), and a non-partial key takes none (`ORM514`). With one partial index, leave it
  out: the build writes it. An index over the one `Int` or `Long` key with other members is no target (`ORM093`) on
  SQLite; a project for [PostgreSQL alone](goodbql-schema.md#a-schema-that-runs-on-postgresql-alone) takes it.
- **`else discard`**: leaves the existing row untouched and returns `null` (or omits the row in a list). Without
  `matched by`, it watches any unique key (and on PostgreSQL, any non-deferrable exclusion constraint such as
  `EXCLUDE USING gist` added in `postgres::sql`, though not a deferrable one). Violations of `NOT NULL`, checks, or
  foreign keys still fail.
- **`else keep`**: leaves the existing row untouched and returns it (the second statement of the batch, in the same round
  trip). Requires `returning` or a `with` binding (`ORM581`). Does not increment `@concurrency`. Over a list, optional
  target members and partial unique indexes are refused (`ORM582`).
- **`else update`**: every block is whole. Write `same` to copy the `insert` assignments (excluding primary key members,
  `matched by` members, and `overwrite` assignments); an assignment in `{ … }` wins over the copied one, and
  `except alias.member, …` leaves a copied member out (`ORM591` for a member not copied or assigned in the block). Neither
  `same` nor `{ … }`, or a `same` that leaves nothing, is `ORM059`.
- **In `else update` and `if`**: the alias is the **stored** row; parameters and the list item are what comes. `=` takes
  what it takes in `set`, `+=` and `-=` change the stored value, and `??=` fills a missing one. Assigning a `matched by`
  member is `ORM091`; assigning a primary key member is `ORM592`. Defaults do not touch the row; a counted `@concurrency`
  member gets 1 more; `overwrite` and `@generated` are refused; the alias cannot be `excluded` (`ORM093`).
- **Condition (`if`)**: takes members of the row, parameters, list item members, `session::x`, and literals — no other
  entity, no subquery, no aggregate (`ORM093`), and it must read the stored row (`ORM594`). When `if` does not hold, the
  row stays completely untouched: no value changes, no `@concurrency` bump, no `UPDATE` trigger fires. **A comparison with
  a missing (`NULL`) value does not hold**; write `r.seen_at is null || r.seen_at <= seen_at` if a missing stored value
  should be replaced. What the method returns when refused is chosen by the trailing `else keep` or `else discard`
  (default: `else discard`).
- **Generated keys**: `matched by` on a `@generated` primary key without `overwrite` can never meet a row (`ORM160`). On
  another unique key it works as usual and `returning` gives the stored key (on PostgreSQL a conflicting row still
  consumes a sequence value).
- **Rights and locking (PostgreSQL)**: both `insert … else update` and `update … else insert` execute
  `INSERT … ON CONFLICT DO UPDATE`, so the database role needs **both `INSERT` and `UPDATE` rights** (and `for: "insert"`
  and `for: "update"` policies both apply), even when the row already exists. When `if` does not hold, PostgreSQL still
  locks the conflicting row for the duration of the transaction.

### What may meet none (`update … matched by … else insert`)

- `matched by` gives the key values with `==` alone (`p.path == path, …`, plus optional `where` for a partial index); the
  new row gets its key from there. `update … matched by` without `else insert`, or over a list, is `ORM590`. So is a
  key value that may be missing (`null`, a `name: Type?`, an optional member of a record, an optional `with` value): a
  missing value meets no row, and each call would insert one more. A computed value (`a ?? b`, a function) is not judged.
- The `where` of a partial index only chooses the index: it does not filter the row that is updated. A new row that does
  not satisfy it stays outside the index, so the next call does not meet it and inserts another. Assign in `else insert`
  the members that the `where` reads.
- `else insert same` copies the `=` assignments of the `update` block. A `+=`, `-=`, `??=`, map-key update, or value
  reading the stored row has no meaning in a new row (`ORM593`) until `{ … }` assigns it or `except` names it.
- Every required member without a default must have a value for the new row, **even when the row nearly always exists**:
  both PostgreSQL and SQLite validate the proposed new row first.
- `else insert` takes no `if`, `keep`, or `discard` (`ORM594`); write conditional updates from the `insert` side.

### What the method gives

| When the row exists | The row | One row (`returning`) | A list (`returning`) |
| --- | --- | --- | --- |
| `else keep` | stays | stored row | stored row |
| `else discard` | stays | `null` | omitted |
| `else update` / `update … else insert` | changes | changed row | changed row |
| `else update if …`, refused | stays | by trailing `else` (`null` or stored row) | by trailing `else` (omitted or stored row) |

Without `returning`, every form returns `ValueTask<int>`, the number of rows written (`1` for a plain `insert` or `else update`, `1` or `0` for `else discard` or `else update if …`); a row that stayed is not counted. What may be
`null` is refused in a `with` binding (`ORM092`) and for `returning` of a single optional member (`ORM093`). The previous
row (`old`) is not available (`ORM093`). The new words (`matched`, `same`, `except`, `keep`, `discard`) are keywords only
in these clauses and stay usable as names of members, parameters, and aliases. See
[the specification](../../specs/083-matched-by/spec.md).

## Records As Parameters

A `record` is a type with members and no table, key or life of its own. It is declared at the level of a module, and a
mutation takes one, or a list of them, as a parameter:

```goql
record NewShift {
  id: Uuid;
  name: String;
  starts_at: Time;
  ends_at: Time?;
}

mutation add_shift(tenant_id: Uuid, venue: Venue, shift: NewShift) {
  insert VenueShift s {
    s.tenant_id = tenant_id
    s.id = shift.id
    s.venue = venue
    s.name = shift.name
    s.starts_at = shift.starts_at
    s.ends_at = shift.ends_at
  }
}
```

`NewShift` is a `sealed partial record` of C# (`public`, or as `GoodbAccessibility` says), and `shift: NewShift` takes one. `shift.member` is written wherever a
parameter of the type of that member can be. A member that holds a reference to an entity with a composite key is that key
(`venue: VenueKey`), and is written whole. The record itself is no value (`ORM441`), a member it does not have is `ORM444`,
and a query takes no record but as a [collection of records](goodbql-schema.md#collections-with-a-table-of-their-own) does.

## An Insert From A List

`from item in list` writes one row for each item of a parameter of type `List<Record>`:

```goql
mutation add_shifts(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
  insert VenueShift s from row in shifts {
    s.tenant_id = tenant_id
    s.id = row.id
    s.venue = venue
    s.name = row.name
    s.starts_at = row.starts_at
    s.ends_at = row.ends_at
  }
}
```

It is **one statement**, whose text does not change with the number of items: PostgreSQL reads one array for each member
that is used (`unnest`), and SQLite one JSON array (`json_each`). Everything a plain `insert` fills is filled, and either
every row is written or none.

- Without `returning` the method gives `ValueTask<int>`, the number of rows written. With `returning` it gives
  `ValueTask<IReadOnlyList<T>>`. Without `order by`, **the order of its rows is not promised**: take the key, or whatever
  tells which item a row came from, along. Append `order by row` (using the alias of the item) after `returning` to get
  the rows in the exact order of the input list:

  ```goql
  mutation add_shifts_ordered(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
    insert VenueShift s from row in shifts {
      s.tenant_id = tenant_id
      s.id = row.id
      s.venue = venue
      s.name = row.name
      s.starts_at = row.starts_at
    }
    returning s
    order by row
  }
  ```

  - Only the bare alias of the item is accepted — no member, direction, or second item (`ORM578`). `order by` without
    `from … in` or without `returning` is `ORM579`; an entity without a primary key is `ORM580`.
  - Goodb matches rows to items using the primary key (computed once in a materialized CTE for defaults, ordered by the
    identity column for `@generated` without calling `nextval`), or by the `matched by` target for `else update` / `else keep`,
    without requiring the key in `returning`. On SQLite, `order by row` inserts one row at a time inside a transaction or
    savepoint so the order holds by construction and a failure at any item leaves nothing.
  - With `else discard` (or `else update … if …` without `else keep`) and `order by row`, discarded items produce no row
    and the remaining rows keep their relative order (position *i* of the result is no longer item *i*).
  - If a trigger replaces the key so that a written row matches no input item, the method throws `InvalidOperationException`
    and forbids committing an active session transaction.
  - The statement runs once when the call is awaited — ignoring the returned list still writes the rows, and enumerating
    it twice never writes again.
- An empty list writes nothing and sends nothing. A null list or item throws `ArgumentNullException`.
- A position that an insert computes (`index:`) follows the order of the list, for each owner, after the positions the
  owner has. Two inserts at once may take the same positions, as two plain inserts may; a `@unique` over the owner and the
  position refuses the second, whole.
- A reference that shares members of the row and gets a key of another owner refuses the whole statement
  (`SharedPartMismatchException`).
- `matched by … else` (`else discard`, `else keep`, `else update`) applies to each item. In `else update`, `row.name` is
  the value that the item would have written, so the insert has to assign that member as it is to a column of its type,
  and a reference that shares members of the row is not read (`ORM445`). One key twice in the list with `else update`
  fails on both databases and writes nothing — with `if` too, because the statement counts items per key itself. With
  `else keep`, or with `else update` and `order by row`, a target with an optional member or a partial unique index is
  refused (`ORM582`).
- After a `with` binding, a list is inserted after its parent. A binding does not hold many rows (`ORM443`). Before the last
  command of a mutation, what the list returns is dropped.
- `from … in` takes nothing but a parameter that is a list of records (`ORM442`): a list of plain values is not one. It is
  not written in a migration, does not write a collection with `table:`, and reads at most 64 members (`ORM443`).

### What it costs

Measured on one machine (arm64, 4 cores, the server in a local container), each way in a transaction that is rolled
back (`InsertManyRows` in the two benchmark projects):

| Rows | PostgreSQL, list | PostgreSQL, loop | SQLite, list | SQLite, loop |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 0.50 ms | 0.22 ms | 0.12 ms | 0.07 ms |
| 100 | 0.99 ms | 12 ms | 0.42 ms | 1.6 ms |
| 10 000 | 46 ms | 1 121 ms | 42 ms | 155 ms |

A list of one row costs more than a plain insert, about twice on either database. So:

- **Where there is always one row, write a plain `insert`**, with the values or a record as its parameter.
- **Where the caller has a collection** (an import, the lines of an order), write the insert from a list, also if it often
  holds one item. It is one statement and one round trip however many rows it writes, all or none of them; a loop of
  plain inserts costs a round trip for each row, and keeps them together only inside a transaction.

## Several Commands And `atomic`

A mutation runs its commands in the order they are written, and gives what the last one gives. A command before the last
that no `with` binds runs, and what it returns is dropped. An `insert` there that writes no row, as under a trigger that
suppresses it, throws `InvalidOperationException`, because nobody would see its count; `else discard` and
`else update … if` may write none. As the last command it gives `0`.

**Several commands are not all or nothing by themselves.** Outside a transaction, what one of them wrote may stay when a
later one fails. `atomic { … }` says which commands are all or nothing:

```goql
mutation place_order(id: Uuid, item: Uuid, note: String) {
  insert Audit a { a.note = note }   # commits on its own when the caller has no transaction

  atomic {                           # the same as atomic(mode: "transaction")
    with o = (insert Order x { x.id = id })
    insert Item i { i.id = item i.order = o }
  }
}

mutation try_reserve(id: Uuid) {
  atomic(mode: "checkpoint") {       # needs a transaction of the caller; undoes the block alone
    update Seat s where s.id == id set { s.taken = true }
    insert Reservation r { r.seat = id }
  }
}
```

- The block gives what its last command gives, and is the result of the mutation when it is the last thing in it.
  `with total = atomic { … }` binds that value.
- A name bound inside a block is not seen after it, and no name is declared twice in a mutation.
- There is no `on failure`: a failure always leaves the mutation as an exception. So a block in a block is refused
  (`ORM541`), as is a block in a query (`ORM542`), one that does not end in a command (`ORM543`) and a mode other than
  `"transaction"` or `"checkpoint"` (`ORM540`).
- `atomic` is a word only where a command starts and `{` or `(` follows it: a parameter, a member, a function or an alias
  of that name is read as before.
- **`ORM585` (warning):** a mutation with more than one write command that are not all in one `atomic` block warns when
  they cannot be sent in one round trip on PostgreSQL (for example because a later command needs a `@generated` or
  `@default(f())` key from an earlier `with`), or for any multi-command write mutation in a project that references the
  SQLite provider alone. The warning names the first command that would stay and appears even if the caller always opens a
  transaction, since the build cannot see it; wrap the commands in `atomic { … }` (which costs nothing inside a transaction
  of the session), or leave it on purpose with `<NoWarn>$(NoWarn);ORM585</NoWarn>` in the project file. A single command
  never warns, even when Goodb makes several statements of it, nor does a mutation containing `atomic(mode: "checkpoint")`
  (which already refuses running outside a transaction).

What each mode sends and what a failure leaves is in
[Sessions And Transactions](sessions-and-transactions.md#all-or-nothing-atomic).

## With Value Flow

`with` binds the result of a command so that a later one can use it:

```goql
mutation create_user_with_post(
  uid: Uuid, email: String, created_at: DateTime, pid: Uuid, title: String) {
  atomic {
    with u = (insert User x {
      x.id = uid
      x.email = email
      x.created_at = created_at
    })
    insert Post p {
      p.id = pid
      p.title = title
      p.status = "draft"
      p.author = u
    }
    returning p.id
  }
}
```

A binding holds **one value**, and the build checks that the value fits each member it is assigned to:

| The binding's command | The value |
| --- | --- |
| `insert` without `returning` | The primary key of the new row |
| `returning x.member` | That member |
| `update` or `delete` without `returning` | The number of affected rows (`Int`) |
| `returning x` or `returning { ... }` | None: build error `ORM045` |

`ORM044` refuses a value of another type than the member; a nullable value for a required member; and, for a reference, an
affected-row count or the key of another entity than the one the reference points to. A binding does not give access to fields,
so `a.id` is not a value: write `returning x.id` in the binding.

A later statement needs the value, so an `update` or a `delete` with `returning` in a binding that matches no row is an error:
the method throws `InvalidOperationException`, and the block around it is undone. Without a block, what the commands before
it wrote stays; in a transaction of the session, the transaction can no longer be committed. The last statement of the
mutation follows [Returning](#returning): without a row it gives `null`, and what the bindings wrote is kept.

## Groups

`group` gathers units under one property of the session:

```goodbql
group products {
  query by_id(id: Int) {
    from p in Product
    where p.id == id
    select p
  }

  mutation rename(id: Int, name: String) {
    update Product p
    where p.id == id
    set { p.name = name }
  }
}
```

```csharp
await session.Products.Rename(3, "Syrup");

var products = session.Products; // a struct that holds only the session: nothing is allocated

foreach (var product in await products.ById(3)) { }
```

- The group name is snake_case, because it becomes a property (`ORM052`). Grouping is optional: units outside a group stay
  directly on the session.
- A group holds `query` and `mutation` units, not entities or scalars, and no other group (`ORM051`).
- A group may be split over several files of the same folder and module.
- A group is a view of the session: its units run in the open [transaction](sessions-and-transactions.md), whether you reach it
  from the session or from `transaction.Session`.
- A result type the generator declares carries the group's name: `ProductsByNameResult`.

Add your own members to a group with an extension block. `Session` is the session the group came from:

```csharp
extension(ProductsGroup products)
{
    public async ValueTask RenameAll(IReadOnlyDictionary<int, string> names)
    {
        await using var transaction = await products.Session.JoinOrBeginTransactionAsync();

        foreach (var (id, name) in names)
        {
            await products.Rename(id, name);
        }

        await transaction.CommitAsync();
    }
}
```

The build refuses these names:

| Code | Case |
| --- | --- |
| `ORM053` | A group and a unit outside any group have the same C# name |
| `ORM054` | A type the group needs (`ProductsGroup`, `ShopGroups`) is an entity, or the group is called `<module>_groups` |
| `ORM055` | A group, or a unit outside any group, named like a member of the session or of `object`, such as `dialect` or `get_type` |
| `ORM056` | A unit of a group called `session`, `equals`, `get_hash_code`, `get_type`, `to_string` or like the group's own type |
| `ORM057` | Two units of one group, or two units outside any group, with the same C# name, in any of the files |

A group named like an entity (`group product` with `entity Product`) is fine.

Two modules may each declare `group products`. A file that imports both namespaces cannot use `session.Products` (`CS9286`): import
one, or name the other group's type:

```csharp
using CatalogProducts = MyApp.Schema.Catalog.ProductsGroup;

var products = new CatalogProducts(session);
```

## Names

The build also refuses, at the line that writes it, a name that the database or C# cannot take:

| Code | Case |
| --- | --- |
| `ORM028` | Two members of one result, shape, `returning` list or entity with one C# name, such as `a_b` and `aB` |
| `ORM115` | A member or unit whose name leaves no C# name (`_`), is one a record already has (`equals`, `get_type`, `clone`), or is the name of the type that holds it |
| `ORM116` | A column called `ctid`, `xmin`, `xmax`, `cmin`, `cmax` or `tableoid`, which PostgreSQL adds to every table |
| `ORM131` | Two types of one namespace with one name: an entity, its `<Entity>Binding`, `<Module>Queries`, `<Module>Commands`, the struct of a group, and the records of results and shapes (`<Unit>Result`, and `<Unit>Result<Reference>` for a nested shape) |
| `ORM150` | `returning` of one optional member on an `update` or a `delete` |

An entity is a class of its own name, so a name that C# keeps (`class`, `int`, `event`, `record`, `file`, `var` and the
like) is `ORM115`, as are `Equals` and `GetHashCode` for an entity with a primary key.

A parameter or a `with` binding may be a C# keyword or a name the generated code uses, but not one that starts with `__`
(`ORM117`). The names of one unit differ from each other, since they share one scope: a parameter or binding with the
name of one before it is `ORM130`. A
unit with a parameter or binding called `cancellationToken` takes its token as `__cancellationToken`.

An entity member, or a reference to one entity, keeps its column when it is renamed:
`version: Int @column("xmin_value");`.
For such a rename `migration create` writes a `todo` with the `rename` in a comment: take the comment out, and the column
stays as it is ([migrations](migrations.md#the-files)).

## SQL Of Your Own

For what GoodbQL does not say yet, such as a recursive query or a session variable, a session runs SQL that you write,
with a typed result and in the same transaction as the units. **The build does not check this SQL**: a mistake in it, or a
column read as another type, is an error when it runs. It is the SQL of one database, so keep it beside the code that knows
which one it has.

- `session.QueryAsync(new CompiledQuery<T>(statement, row => …))` gives the rows. `row.GetValue<T>(i)` reads the column at
  position `i`, from 0, and `row.IsNull(i)` says whether it is NULL; read an optional column only after asking.
- `session.ExecuteWriteAsync(statement)` runs a statement that changes rows and gives how many it changed.
- `new PreparedStatement(sql, parameters => parameters.Write(1, value))` carries the values, which are never written into the
  SQL. The first parameter is 1. PostgreSQL writes it `$1`, `$2`, …; on SQLite write `@p1`, `@p2`, …, which are the names
  that its provider binds.

This walks a tree of categories on PostgreSQL, which takes a recursive query:

```csharp
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

public sealed record Category(int Id, string? Note);

public static class CategoryTree
{
    private const string Subtree = """
        WITH RECURSIVE subtree AS (
            SELECT id, note FROM categories WHERE id = $1
            UNION ALL
            SELECT c.id, c.note FROM categories c JOIN subtree s ON c.parent_id = s.id
        )
        SELECT id, note FROM subtree ORDER BY id
        """;

    private const string Hide = """
        WITH RECURSIVE subtree AS (
            SELECT id FROM categories WHERE id = $1
            UNION ALL
            SELECT c.id FROM categories c JOIN subtree s ON c.parent_id = s.id
        )
        UPDATE categories SET hidden_by = $2 WHERE id IN (SELECT id FROM subtree)
        """;

    extension(ISession session)
    {
        public IAsyncEnumerable<Category> CategoriesUnder(int root) =>
            session.QueryAsync(new CompiledQuery<Category>(
                new PreparedStatement(Subtree, parameters => parameters.Write(1, root)),
                static row => new Category(row.GetValue<int>(0), row.IsNull(1) ? null : row.GetValue<string>(1))));

        public ValueTask<int> HideCategoriesUnder(int root, string editor) =>
            session.ExecuteWriteAsync(new PreparedStatement(
                Hide,
                parameters =>
                {
                    parameters.Write(1, root);
                    parameters.Write(2, editor);
                }));
    }
}
```

The statements take part in the transaction of the session, as the units do:

```csharp
await using var transaction = await session.BeginTransactionAsync();

var under = await session.CategoriesUnder(1).ToListAsync();
var hidden = await session.HideCategoriesUnder(1, "editor-1");

await transaction.CommitAsync();
```

A query runs only when it is read, and one call of a session ends before the next begins: here `ToListAsync` reads all the rows
before `HideCategoriesUnder` runs.

## Several Results Without `from`

A query that needs several results at once, or a single aggregate over a table, has no main `from`. Everything is evaluated in
one statement and one round trip, and always gives one row: the generated method returns `ValueTask<{Unit}Result>` (or
`ValueTask<T>` when selecting a single value), not `IAsyncEnumerable`.

**One snapshot.** All the results are read from the same snapshot of the database, on PostgreSQL at any isolation level and on
SQLite, with no transaction to begin: the total counts the rows that the page was taken from, whatever others commit meanwhile.
Two calls are two statements, and may see different data. The exception is what a declared function reads by itself: on
PostgreSQL a `VOLATILE` function, which is the default of `CREATE FUNCTION`, takes a new snapshot for its own queries at
`read committed`. Declare one that only reads as `STABLE`.

```goql
query orders_page(customer: Uuid, offset: Int, status: optional String) {
  let matching = (
    from o in Order
    where o.customer.id == customer
    where o.status == status when status
    select o
  )
  select {
    items = (
      from o in Order
      where o.customer.id == customer
      where o.status == status when status
      order by o.day descending
      skip offset
      take 20
      select o { id, total }
    ),
    total = matching.Count(),
    has_open = matching.Any(o => o.open)
  }
}

query order_count(customer: Uuid) {
  select (from o in Order where o.customer.id == customer select o).Count()
}
```

- Each selected value may be a query in parentheses (a collection or an aggregate), a call of a declared function, a parameter,
  a `let` defined before `select`, `session::name`, `std::now()`, or an expression over them.
- Aggregates over no rows follow the rules above: `Count` is `0`, `Any` is `false`, `All` is `true`, `Sum` is `0`, and
  `Average`, `Min`, and `Max` are `null`.
- `into` works on the top-level `select { … }` and on any nested shape or query in parentheses; `into` on a single-value
  `select` is `ORM059`.
- Optional filters (`where … when`, `skip … when`, `take … when`) work inside the parenthesized queries of a query without
  `from`, and so do `group`, `session::x`, and `@postgres::policy`.
- Row clauses at the top level (`where`, `join`, `order by`, `skip`, `take`, row locks), `select distinct`, and an empty
  `select { }` are refused (`ORM375`).

## Lists And Explicit Streams (`stream query`)

A `query` with `from` returns `ValueTask<IReadOnlyList<T>>`: it runs as soon as it is called, reads every row before returning
without boxing or copying the list, gives an empty list (never `null`) when no row matches, and releases the reader immediately
so the next command of a transaction can run right away. A failure at any row fails the call.

```csharp
var users = await session.UsersByEmail("ada@example.com");
var user = users.SingleOrDefault();
```

When you want to stream rows one by one — for a large export or early exit — declare `stream query` (at module level or inside
a `group`):

```goql
stream query all_books() {
  from b in Book order by b.id select b
}
```

A `stream query` returns `IAsyncEnumerable<T>`: nothing is sent until it is enumerated, each enumeration sends it again, and
while open it holds the connection until the last row or disposal. `stream` is a keyword only before `query` (members,
parameters, aliases, groups, and units may still be named `stream`). Writing `stream` before a query without `from` or before
a `mutation` is `ORM584`.

`session.QueryAsync(...)` (raw SQL written in C#) stays a stream (`IAsyncEnumerable<T>`). From .NET 10 on, `System.Linq` has
`SingleOrDefaultAsync()`, `FirstOrDefaultAsync()`, `AnyAsync()` and `ToListAsync()` for async streams with no extra package.

A query without `from` always produces one row and returns `ValueTask<T>` directly:

```csharp
var page = await session.OrdersPage(customerId, offset: 0);
var count = await session.OrderCount(customerId);
```

### Is there one?

To ask only whether a matching row exists without reading any row back, write a query without `from` using `.Any()`:

```goql
query has_open_order(customer: Uuid) {
  select (from o in Order where o.customer.id == customer && o.open select o).Any()
}
```

```csharp
bool open = await session.HasOpenOrder(customerId);
```

## Parameters Compared With Values

A parameter has a type that compares with what it meets, in `where` and everywhere else an expression is written, or the
unit is `ORM058` (`ORM048` for a `DateTime` with a `LocalDateTime`): the member's own type, two numbers or two texts.
As in C#, a `Decimal` is not compared with a `Float` or a `Double`. A `Json` or `JsonText` parameter also compares with a
`String` or `Char` member, and a `String` that holds a JSON document with a `Json` member; a `Char` does not. This is wider
than what an assignment takes: `a.count == x` accepts a `Long` for an `Int`.
## Removed Forms

| Removed | Write instead |
| --- | --- |
| `from User u` | `from u in User` |
| `@email` | `email` |
| `asc`, `desc` | `ascending`, `descending` |
| `orderby` | `order by` |
| `limit`, `offset` | `take`, `skip` |
| `and`, `or`, `not x` | `&&`, `\|\|`, `!` |
| `= …;`, `.email`, `:=` | brace-delimited blocks, `u.email`, `=` |
| `on conflict (…) update \| ignore \| keep` | `matched by … { … } else update \| discard \| keep` |

Words that are written apart are refused when joined, in any casing, with the spelling to use: `orderby` (`order by`), `orderByDescending`
(`order by … descending`), `thenby` and `thenByDescending` (`order by a, b`), `matchedby` (`matched by`), `notin` (`not in`), `isnull`,
`isnot` and `isnotnull` (`is null`, `is not`, `is not null`). The error is `ORM020`. As names, these words stay free.

See the [migration note](../../tooling/docs/migration-016-predicates.md).
