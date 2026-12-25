# Queries And Mutations

GoodbQL unit files use the `.goql` extension. They contain read `query` units and write `mutation` units.

The grammar is a LINQ-style syntax with explicit aliases, alias-qualified members, brace-delimited blocks, and C#/TypeScript-style operators.
Every parameter is written with `@`, where it is declared and where it is used.

## Query

```goql
query users_by_email(@email: String) {
  from u in User
  where u.email == @email
  select u
}
```

Query clause order is:

```text
from -> where* -> order by -> skip -> take -> select
```

Members must be alias-qualified, such as `u.email`. A name introduced by `with` is not a parameter and takes no `@`.

## Order

`order by` takes any sortable expression that reads at least one member, each key `ascending` (the default) or `descending`:

```goql
query posts_by_weight(@bonus: Int) {
  from p in Post
  order by p.author.name, p.title.Length * 2 + @bonus descending, p.summary ?? p.title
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

mutation remove_words_below(@bound: String) { delete Word w where w.text < @bound }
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
query user_contacts(@since: DateTime) {
  from u in User
  where u.created_at >= @since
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
(`ORM063`). `List<T>` declares a list, which becomes an `IReadOnlyList<T>`. A parameter cannot be declared twice (`ORM064`) or start
with `__` (`ORM117`).

## Predicates

From the tightest to the loosest: `.member` and `.Method()`; `!` and unary `-`; `*` `/` `%`; `+` `-`; comparison (with `in`, `is` and
`like`, which do not chain); `&&`; `||`; `??`; `c ? a : b`. Parentheses group.

| Form | Meaning |
| --- | --- |
| `==` `!=` `<` `<=` `>` `>=` | Comparison of members, parameters and literals of compatible types. |
| `a && b`, `a \|\| b`, `!(a)` | Logic. `!` applies to a boolean member, to a call that returns `Bool`, or to parentheses. |
| `x is null`, `x is not null` | Whether a value is missing. `== null` is an error. |
| `x in [1, 2]`, `x not in @ids` | Membership in a literal list or in a list parameter. |
| `"text"`, `42`, `1.5`, `true` | Literals. Text takes `\"`, `\\`, `\n`, `\r` and `\t`. |

`where` may be repeated, and every clause applies:

```goql
query posts_to_review(@author: String) {
  from p in Post
  where p.status == "draft" || p.status == "review"
  where p.author.email == @author && p.deleted_at is null
  select p
}
```

Comparisons with a missing value follow SQL: `p.status != "draft"` does not return a row without a status. This differs from C#.

A condition may navigate references, such as `p.author.email`. A reference that is absent on a row does not drop the row when
another side of `||` matches.

`in` sends a list parameter as one value, so the statement is the same for any number of items. An empty list matches nothing, and
`not in` with an empty list matches everything.

A date, time or UUID has no literal in a `where`: pass it as a parameter.

## Arithmetic

`+ - * / %` and unary `-` work on numbers, in `where`, in the members of `select { … }`, in `order by` and on the right side of an
assignment. A `check` constraint takes none of them. The result type is the one C# would give:

| Operands | Result |
| --- | --- |
| `Byte`, `Short`, `Int` with each other | `Int` |
| `Long` with `Byte` … `Long` | `Long` |
| `Float` with `Byte` … `Float` | `Float` |
| `Double` with `Byte` … `Double` | `Double` |
| `Decimal` with `Byte` … `Long` or `Decimal` | `Decimal` |
| `Decimal` with `Float` or `Double` | build error |
| `Char`, `Bool`, `Uuid`, dates, times, JSON | build error |

- Unary `-` gives `Int` for `Byte`, `Short` and `Int`, and the operand's type otherwise.
- A number literal takes the type of the other side when its value fits; otherwise a whole number is an `Int`, `Long` or `Decimal`, and a
  number with a fraction a `Double`.
- Integer division truncates towards zero, and `%` takes the sign of the dividend. A literal zero divisor of an integer or `Decimal` is a
  build error. `%` of a `Float` or `Double` is a build error.

### Decimal

Both databases give the same digits. `+ - * %` are exact, and `/` is rounded to 12 decimal places, half away from zero. A computed value
that is stored or returned is rounded, only when it is longer, to the 28 significant digits a `decimal` holds. SQLite computes with
functions the provider registers on every connection (`goodb_decimal_*`), so SQL run by another tool on the same file does not have them.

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
condition takes `b`. `a ?? b` gives `a`, or `b` when `a` is missing; `a` must be able to be missing unless it is a `String`.

## Optional Filters

A clause that depends on an `optional` parameter says so with `when`:

```goql
query search_posts(@status: String, @author: optional String, @title: optional String) {
  from p in Post
  where p.status == @status
  where p.author.email == @author when @author
  where p.title == @title || p.status == @title when @title
  select p
}
```

The clause is part of the command only when the caller supplied the value, and then as a whole. `when` takes one optional parameter, or
several joined by `&&`. It asks whether the value was supplied: `when @flag` on an `optional Bool` also applies for `false`.

An optional parameter used in a clause whose `when` does not name it is an error that shows the clause to write (`ORM061`). The SQL is
assembled from pieces fixed at build time.

## Paging

```goql
query user_page(@offset: Int, @size: Int) {
  from u in User
  order by u.email
  skip @offset
  take @size
  select u
}
```

`skip` and `take` accept an integer literal or parameter, and may take a `when` like `where` does. A negative literal is a build error
(`ORM068`); a negative argument throws `ArgumentOutOfRangeException`. Without `order by` the page is not deterministic (`ORM067`,
a warning).

In a shape with a collection, the page counts root rows and is chosen before the children are read, so only the children of the page's
rows are read.

## Shape Query

A shape selects an object with its relationships, in one round trip. Braces after a reference or a collection choose its members:

```goql
query article_with_tags(@id: Uuid) {
  from a in Article
  where a.id == @id
  select a {
    title,
    writer: { name },
    tags: { label, owner: { name } }
  }
}
```

The result is a tree of immutable records: `Writer` is a nested record, nullable when the reference is optional, and `Tags` is an
`IReadOnlyList`, empty when there are no elements. Every value reads exactly as it does through the entity.

- The elements of a collection come in no particular order.
- An element can select references at any depth, but not another collection (`ORM037`).
- The collection's entity needs one reference back to the owner, such as `Tag.article`: without any (`ORM038`) or with several
  (`ORM039`), its elements cannot be told.

A composition such as `select { title = a.title, editor = a.editor.name }` reads through references too. When `editor` is optional, the
member is null for a row without one, so a record named in `into` has to declare it as nullable.

## Into A Type Of Your Own

A composition may build a type you declare, such as a record of your application layer:

```goql
query article_feed(@id: Uuid) {
  from a in Article
  where a.id == @id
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

Only a composition takes `into`: after a `select` of an entity, of members or of a shape it is a build error (`ORM059`).

## Mutation

```goql
mutation create_user(@id: Uuid, @email: String, @created_at: DateTime, @version: Int) {
  insert User u {
    u.id = @id
    u.email = @email
    u.created_at = @created_at
    u.version = @version
  }
}
```

Mutations support `insert`, `update`, and `delete`. Assignment uses a single `=` inside insert and set bodies.

The right side may be computed. In `set`, it may read members of the row being changed (not through a reference), and `+=` and `-=` add to
and subtract from the stored value:

```goql
mutation take_stock(@id: Uuid, @n: Int) {
  update Product p
  where p.id == @id && p.stock >= @n
  set {
    p.stock -= @n
    p.sold = p.sold + @n
  }
}
```

The computation happens in the database, so no read comes first and concurrent commands do not lose each other's changes. A computed value
must convert implicitly to the member, as in C#, and must not be able to be missing when the member is required. `+=` also appends text. A
missing stored value stays missing. An `insert` has no stored row, so it takes computations over parameters and literals only.

The `where` of an `update` or `delete` takes the same predicates as a query, including references:

```goql
mutation archive_posts_of(@email: String) {
  update Post p
  where p.author.email == @email && p.status != "archived"
  set { p.status = "archived" }
}
```

A mutation takes no `optional` parameter (`ORM062`): leaving a filter out would widen the rows it changes.

A write that a database would refuse is a build error: an empty `insert` or `set` block (`ORM059`), a member assigned
twice (`ORM028`), a function other than `std::now()` (`ORM059`), and an `insert` that leaves out a required member or
reference (`ORM026`). Required means not marked `?`; only a `concurrency` member has a default. The build knows only
what the schema declares, so `ORM026` also applies where an existing database gives the column a default or generates
it as an identity: such a member cannot be left out of an `insert` yet.

## Returning

`returning` controls the result of a mutation:

```goql
mutation create_user_id(@id: Uuid, @email: String, @created_at: DateTime, @version: Int) {
  insert User u {
    u.id = @id
    u.email = @email
    u.created_at = @created_at
    u.version = @version
  }
  returning u.id
}
```

- `returning u` returns the entity.
- `returning u.id` returns a scalar.
- `returning { u.id, u.email }` returns a projection.

On an `update` or a `delete`, the row may not be there:

- The method returns a nullable result, and `null` means that no row matched: `User?`, a nullable projection, or the member
  (`Guid?`). Not finding the row is an ordinary result, so the call does not fail and a transaction of the caller can commit.
- `returning u.nickname` of an optional member is a build error (`ORM150`), because `null` would not say whether the row was
  there. Write `returning { u.nickname }`.
- When several rows match, all of them change, and the method returns the first one the database sends, which is not a
  chosen one.

An `insert`, with or without `on conflict … update`, always gives a row, so its result is not nullable.

## Upsert

An `insert` can say what to do when a row with its key already exists:

```goodbql
mutation receive_product(@id: Int, @name: String, @unit_price: Decimal, @quantity: Int) {
  insert Product p {
    p.id = @id
    p.name = @name
    p.unit_price = @unit_price
    p.units_in_stock = @quantity
  }
  on conflict (p.id) update {
    p.unit_price = @unit_price
    p.units_in_stock += @quantity
  }
  returning p
}
```

It is one statement (`INSERT … ON CONFLICT`), so two sessions that run it for the same key do not lose each other's changes.
On an entity with one key, neither gets an error. Nothing is read before the write.

With a second `unique` constraint, two sessions that insert the **same new row** together can fail on PostgreSQL with a unique
violation (`23505`) on the other key, because `ON CONFLICT` watches only the key it names. This happens with `update` and with
`ignore`. Run the call again: the row is there by then, and the call succeeds. Inside a transaction of yours, dispose it and run
the whole unit of work again. Goodb does not retry by itself.

- The members after `on conflict` are the primary key or one `unique` constraint of the entity, in any order; a reference stands for
  its foreign key (`ORM090`).
- With `update`, the row cannot be called `excluded` (`ORM093`); the database uses that name.
- In `update`, `=` takes what it takes in `set`, and `+=` and `-=` change the stored value. A member on the right side is the stored
  one. The block cannot assign a member of the key (`ORM091`) and cannot be empty.
- `on conflict (…) ignore` leaves the existing row. The method then returns a nullable result, and null means that the row existed.
- A conflict on another unique key is an error of the database.

| Clause | The method returns |
| --- | --- |
| `update` | What a plain `insert` returns, read from the row as stored |
| `ignore` | The same, nullable |

In a `with` binding, `update` works like `insert`, and `ignore` is a build error (`ORM092`). An entity with a `concurrency` member
takes `ignore` only (`ORM094`). The previous row (`old`), a condition on the update and many rows are not supported (`ORM093`). See
[the specification](../../specs/023-upsert/spec.md).

## With Value Flow

`with` binds the result of a command so that a later one can use it:

```goql
mutation create_user_with_post(
  @uid: Uuid, @email: String, @created_at: DateTime, @version: Int, @pid: Uuid, @title: String) {
  with u = (insert User x {
    x.id = @uid
    x.email = @email
    x.created_at = @created_at
    x.version = @version
  })
  insert Post p {
    p.id = @pid
    p.title = @title
    p.status = "draft"
    p.author = u
  }
  returning p.id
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
the method throws `InvalidOperationException` and nothing the mutation wrote is kept. The last statement of the mutation follows
[Returning](#returning): without a row it gives `null`, and what the bindings wrote is kept.

## Groups

`group` gathers units under one property of the session:

```goodbql
group products {
  query by_id(@id: Int) {
    from Product p
    where p.id == @id
    select p
  }

  mutation rename(@id: Int, @name: String) {
    update Product p
    where p.id == @id
    set { p.name = @name }
  }
}
```

```csharp
await session.Products.Rename(3, "Syrup");

var products = session.Products; // a struct that holds only the session: nothing is allocated

await foreach (var product in products.ById(3)) { }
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
| `ORM150` | `returning` of one optional member on an `update` or a `delete` |

A parameter or a `with` binding may be a C# keyword or a name the generated code uses, but not one that starts with `__`
(`ORM117`). The names of one unit differ from each other (`ORM064`). A unit with a parameter or binding called
`cancellationToken` takes its token as `__cancellationToken`.

An entity member, or a reference to one entity, keeps its column when it is renamed:
`version: Int { annotation column("xmin_value"); }`.

## Removed Forms

| Removed | Write instead |
| --- | --- |
| `from User u` | `from u in User` |
| `email` (a parameter without prefix) | `@email` |
| `asc`, `desc` | `ascending`, `descending` |
| `orderby` | `order by` |
| `limit`, `offset` | `take`, `skip` |
| `and`, `or`, `not x` | `&&`, `\|\|`, `!` |
| `= …;`, `.email`, `:=` | brace-delimited blocks, `u.email`, `=` |

Words that are written apart are refused when joined, in any casing, with the spelling to use: `orderby` (`order by`), `orderByDescending`
(`order by … descending`), `thenby` and `thenByDescending` (`order by a, b`), `onconflict` (`on conflict`), `notin` (`not in`), `isnull`,
`isnot` and `isnotnull` (`is null`, `is not`, `is not null`). The error is `ORM020`. As names, these words stay free.

See the [migration note](../../tooling/docs/migration-016-predicates.md).
