# Groups, Collections, Functions, And Raw SQL

Organizing units into groups, reading and updating value collections and collection tables, calling database functions, running raw SQL, and unit naming rules.

## Groups

`group` gathers units under one property of the session:

<!-- example:goql
entity Product {
  id: Int @primary;
  name: String;
}
-->
```goodbql
group products {
  query by_id(id: Int) {
    from p in Product
    where p.id == id
    select one p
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

Product? product = await products.ById(3);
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

Two modules may each declare `group products`. In a file that imports both namespaces C# refuses `session.Products` as ambiguous
(`CS9339`, or `CS9286` from an older compiler). Import one of them alone, or name the type of each group and make it from the
session, which is all that `session.Products` does:

```csharp
using CatalogProducts = MyApp.Schema.Catalog.ProductsGroup;
using SalesProducts = MyApp.Schema.Sales.ProductsGroup;

var catalogProducts = new CatalogProducts(session);
var salesProducts = new SalesProducts(session);
```

## Collections Of Values

[A collection of values](references-and-collections.md#collections-of-values) is a column, and these statements read, write and search it.
`Set<V>`, `List<V>`, `Bag<V>` and `Map<K, V>` are also types of a parameter, with the C# types of the member.

<!-- example:define product_values goql
entity Product {
  id: Long @primary;
  tags: Set<String>;
  images: List<String>;
  titles: Map<String, String>;
}
-->

<!-- example:uses product_values -->
```goql
mutation retag(id: Long, tags: Set<String>, tag: String, language: String, title: String) {
  update Product p where p.id == id set {
    p.tags += tag
    p.titles[language] = title
  }
}

query tagged(tag: String) {
  from p in Product
  where tag in p.tags && has_key(p.titles, "en")
  select p { id; tags; images = count(p.images) }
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

**Searching.** `x in p.tags` looks in a `Set`, a `List` and a `Bag`, and `has_key(p.titles, k)` asks a `Map`; `count(p.tags)` counts items or entries. Collections are not compared with `==`, sorted by or grouped by.

On PostgreSQL the searches are `@>` and `?`, which a GIN index serves ([indexes](types-and-constraints.md#indexes)):

```goodbql
entity Product {
  id: Int @primary
  tags: Set<String> @postgres::index(using: "gin")
  titles: Map<String, String> @postgres::index(using: "gin")
}
```

A collection [read from an entity](references-and-collections.md#read-from-an-entity) is read and searched the same way, and is written
through that entity.

### One Item Of A Map

`map[key]` is the item of the key, in `select`, `where` and `let`. There may be none, so it is **always optional**:

<!-- example:uses product_values -->
```goql
query titled(locale: String) {
  from p in Product
  let title = p.titles[locale]
  where title is not null
  select p { id; title = title }
}
```

- The key is any expression of the type of the key of the map. A literal of another type does not build.
- In a map of values the item is the value. In a [map of entities](references-and-collections.md#collections) it is the entity:
  `p.titles[locale]?.text`, `title = p.titles[locale] { text }` in a shape, or the whole of it.
- The optional rules apply: `?.` reaches a member, and `is null` or `is not null` asks whether there is an item.
- An item of a map of entities is read with a join on the owner and the key, which the index of the unique key serves. Naming
  the same item more than once reads it once.
- Only a `Map` has items by key. A `List`, a `Set` and a `Bag` refuse `[…]` (`ORM405`): the position of an element of a `List`
  would be ambiguous, since its index may have holes.

## Collections With A Table Of Their Own

[A collection with `table`](references-and-collections.md#collections-with-a-table-of-their-own) is written with the spellings above: `=`,
`+=`, `-=`, `p.titles[key] = value` and `p.titles -= key`. A `record` and the collections of it are types of a parameter.

<!-- example:goql
record Address {
  street: String;
  zip: String?;
}

entity Customer {
  id: Long @primary;
  addresses: List<Address>(table: "customer_addresses");
}
-->
```goql
mutation move_in(id: Long, address: Address) {
  update Customer c where c.id == id set { c.addresses += address }
}

query living_at(zip: String) {
  from c in Customer
  where any(from a in c.addresses where a.zip == zip)
  select c { id; addresses: { street; zip } }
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
- `any`, `all`, `count`, `in` and `has_key` read the rows of the owner. Inside `from a in c.addresses`, `a` is the value, or the
  item of a `record` with its members.

## Functions Of The Database

A [declared function](custom-types-and-database-features.md#functions-of-the-database) is called by its name in its module, and as
`module.name` from another (`module::name` is `ORM105`). A call is an expression of the declared type, anywhere an expression is: `where`, `select`,
`order by`, `let`, `join … on`, aggregates, shapes, the values of an `insert` or an `update`, and as an argument of another
call.

<!-- example:goql
function unaccent(value: String): String = "public.unaccent";

entity User {
  id: Uuid @primary;
  name: String;
}
-->
```goql
query by_name(name: String) {
  from u in User
  where unaccent(u.name) == unaccent(name)
  order by unaccent(u.name)
  select { u.id; plain = unaccent(u.name) }
}
```

An argument is converted to the type of its parameter as C# converts without a cast, and one that can be null goes only to a
parameter with `?` (`ORM373`). Values of the caller are bound, never written into the SQL.

A query can also select calls without `from`, and gives one row: `select f(…)` gives the value, and `select { a = f(…); … }` a
record `{Unit}Result`. Its method returns a `ValueTask`, as that of every query without `from`: see
[Several Results Without `from`](shapes-joins-and-subqueries.md#several-results-without-from). A function is declared to give one value. One that gives
several rows in the database (`RETURNS SETOF`), or none, makes such a query throw `InvalidOperationException`: read its rows
with a [statement of your own](#sql-of-your-own).

<!-- example:goql
function next_number_of(seq: String): Long = "public.next_number_of";
-->
```goql
query next_number(seq: String) {
  select next_number_of(seq)
}
```

In a query over rows, how many times the database calls a function is for it to decide, so one that gives another result each
time, as the next number of a sequence, may give one number for all the rows on one database and one for each on the other. Call
it in an `insert`, or in a query without `from`.

A parameter or a result may name the PostgreSQL type of its value, so that a column of that type is passed as it is and
everything else is cast to it: see [column types of a function](custom-types-and-database-features.md#column-types-of-a-function).

A `@check` does not call a declared function (`ORM374`): the database asks there that it give the same result every time, which
the declaration does not say. It calls [some of the language](types-and-constraints.md#check-constraints). A `@default` may call one, with literals as arguments: see
[a default that a function gives](schema-basics.md#a-default-that-a-function-gives).

## Functions With A Body

A calculation that several units repeat can have a name. A function with a body in braces is written in GoodbQL, at the level of
a module:

<!-- example:goql
entity Order {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  rate: Decimal
}
-->
```goql
function net(total: Decimal, discount: Decimal?) {
  total - (discount ?? 0)
}

function net_with_tax(total: Decimal, discount: Decimal?, rate: Decimal): Decimal {
  let base = net(total, discount)
  base + base * rate
}

query totals() {
  from o in Order
  where net(o.total, o.discount) > 100
  select { o.id; net = net(o.total, o.discount); taxed = net_with_tax(o.total, o.discount, o.rate) }
}
```

**The build writes the body where it is called**: `net(o.total, o.discount)` is `o.total - COALESCE(o.discount, 0)` in the SQL.
The database has no such function, no migration mentions it, SQLite has it too, and an index over what the body reads still
serves a `where` that calls it.

- `=` names a function of the database, and `{ }` is a body: any number of `let`, and then one expression, which is the
  result. There is no `return`.
- The type of the result may be left out, and is then the one of the body, with `?` when the body can be null. Hover shows it.
  Where it is written, the body has to be of that type (`ORM702`).
- A body means the same at every call: where it can be null because of a parameter with `?`, its result is optional even for an
  argument that is always there, and a function whose parameter has no `?` gives one that is not.
- A parameter is a value type, with `?` where it takes null. Collections and `@postgres::column_type` are of functions of the
  database (`ORM370`). A `scalar` is of neither: write the type that it extends, `at: DateTime` for a `scalar Instant extending
  DateTime`, which takes the values of the scalar as they are. A result is then of that type, in C# too.
- It is called where a function of the database is, in queries and mutations, as `module.name` from another module and from
  other bodies. The database keeps what is in a `check`, a `policy`, a `view`, an index or a `@default`, and none of them calls
  one (`ORM374`, `ORM508`, `ORM156`). Write the expression in the view, or call the function in the query that reads it.
- A body only computes: it reads no query, aggregates no rows and reads no `session.` value (`ORM700`). Give it those as
  arguments.
- A function does not call itself, directly or through others (`ORM701`, with the path), and what a call becomes has a limit
  of size (`ORM704`).

An argument is one value, however often the body reads it. One that calls [`@pure`](custom-types-and-database-features.md#a-pure-function)
functions alone is written in each place that the body reads it, as `a + b` is: where the body reads it twice, it is two calls
for each row, and `let t = tax(s.amount)` makes it one. One that may be another value each time it is computed, as what another
function of the database gives, is computed once for each row, before the clause that calls. Where there is no place for that,
it is `ORM703`: in a mutation, in a query in parentheses, after a `group`, in the `on` of a `join`, in the keys of a `group` or a
`pick`, where it reads the row of a `join`, or a `let` that is computed once, from before a `pick`, or from before a page
(`skip`, `take`) that another clause follows, in a clause with `when`, and on a side of `? :`, `??`, `&&` or `||` that is
not always computed. Name it with a `let` of the query before, or pass it as a parameter of the unit. An argument that the body does not read is held to the same
rules, and is not in the SQL; nor is a `let` that only such arguments name.

## Computed Members Of A Type

A calculation over one value can be a member of its type. An `extension`, at the level of a module, names the type, and each
member is a [function with a body](#functions-with-a-body) whose argument is `this`:

<!-- example:goql
entity Order {
  id: Int @primary
  day: Date
  due: Date?
  contact: Email
}
-->
```goql
scalar Email extending String

extension Date {
  quarter: Int { (this.month + 2) / 3 }
  half_year {
    let quarter = this.quarter
    quarter > 2 ? 2 : 1
  }
}

extension Email {
  is_internal { ends_with(this, "@example.com") }
}

query of_a_quarter(asked: Date) {
  from o in Order
  where o.day.quarter == asked.quarter && !o.contact.is_internal
  select { o.id; o.day.quarter; due_in = o.due?.quarter }
}
```

**The build writes the body where the member is read**: `o.day.quarter` is `(month of o.day + 2) / 3` in the SQL. It is no
column, and the database and the migrations know of it only where an
[index is over it](types-and-constraints.md#an-index-over-a-computed-member).

- The type is a value type, or a `scalar` of the module or of another (`module.Email`). The members of `String` are those of
  each `scalar` over it too; the members of a `scalar` are of its values alone. Collections and records have none (`ORM370`).
  The parameter and the result of a function are of the type under a `scalar`, so they have the members of that type alone.
  For an entity, a trait or a view, see [below](#computed-members-of-a-row).
- The type of the result may be left out, as for a function. A member takes no parameters: write a function for that.
- An `extension` serves the whole project, whatever module declares it.
- It is read in queries and mutations, of anything that has the type: a member, a parameter, a `let`, a key of a group, a
  result. `select { o.day.quarter }` names the field `quarter`. What the database keeps reads none, and
  says so: a `view` (`ORM374`), a `check`, a `policy` and the `where:` of an index.
- A member of a value that is missing is missing, whatever the body would give for it: `o.due?.quarter` is null where `due`
  is, and so is a member whose body is `this == "" ? 1 : 2`.
- A body only computes (`ORM700`), and does not read itself (`ORM701`). A value that may be another one each time is
  computed once, or is `ORM703`, as an argument is; a member that calls [`@pure`](custom-types-and-database-features.md#a-pure-function)
  functions alone is written wherever it is read, as such a call is.
- A literal of a body is written in the SQL, and is not a parameter of it.
- A member has a name that nothing else of the type has (`ORM371`): not another member, in any `extension`; not what the type
  has by itself, as `year` of a `Date`; not a function of the module or of the language that takes that type alone, as
  `length` of a `String` and `hours` of an `Int`. Where two modules declare a `scalar` of one name, neither is extended (`ORM370`).

### Computed Members Of A Row

An `extension` of an entity, a `trait` or a `view` gives a member to each row. What extends a `trait` or an `abstract entity` is of
every entity that has it:

<!-- example:goql
abstract entity Person {
  first: String
  last: String
}
entity Customer extending Person {
  id: Int @primary
}
entity Seller extending Person {
  id: Int @primary
}
-->
```goql
entity Sale {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  customer: Customer
  seller: Seller?
}

extension Person {
  full_name: String { this.first + " " + this.last }
}

extension Sale {
  net: Decimal { this.total - (this.discount ?? 0) }
}

query large_sales(least: Decimal) {
  from s in Sale
  where s.net >= least
  order by s.customer.full_name
  select s { id; net; customer = s.customer.full_name; seller = s.seller.full_name }
}
```

`s.net` is `total - coalesce(discount, 0)` in the SQL, so the two queries, by the member and by hand, are the same one. What is said
above holds, and this too:

- **It is no column.** `select s` does not bring it and the C# type does not have it: name it in a list or a shape, as `net` here, and
  the result has it. `insert`, `set` and `returning` refuse it (`ORM374`): read it in a query. With `@stored` after its name the table
  [keeps it in a column](types-and-constraints.md#a-computed-member-that-the-table-keeps), and all that is said here is the same.
- `this` is the row, and the body reads what the row itself holds: its members, the key of a reference (`this.customer.id`), and its
  other computed members. `this.customer.first` would be a join that the query does not show, and a collection or a query would be
  another one (`ORM700`): read those in the query, where `s.customer.full_name` makes the join that `s.customer.first` makes.
- Through a reference that may be missing it is null where the row is missing, whatever the body would give. The alias of a
  `left join` is read with `?.`, as for a column.
- It is read where a function with a body is called: `where`, `order by`, `group by`, `let`, an aggregate, a shape, a named query, the
  `where` of an `update` or `delete`, and the value of a `set`. A `check`, a `policy`, the `where:` of a `unique` and the query of a
  `view` read none (`ORM374`). A `view` can be extended itself.
- A policy of the entity holds as always: the database applies it to the rows, before the member is computed.
- Its name is that of no member of the row, in the entity or in what it extends (`ORM371`, at both places). Two traits of one entity
  that are given the same name have it too. A function may have the same name.

## SQL Of Your Own

For what GoodbQL does not say yet, such as a recursive query or a session variable, a session runs SQL that you write,
with a typed result and in the same transaction as the units. **The build does not check this SQL**: a mistake in it, or a
column read as another type, is an error when it runs. It is the SQL of one database, so keep it beside the code that knows
which one it has.

- `session.QueryAsync(new CompiledQuery<T>(statement, row => …))` gives the rows. `row.GetValue<T>(i)` reads the column at
  position `i`, from 0, and `row.IsNull(i)` says whether it is NULL; read an optional column only after asking.
- `session.ExecuteWriteAsync(statement)` runs a statement that changes rows and gives how many it changed.
- `new SqlStatement(sql, parameters => parameters.Write(1, value))` carries the values, which are never written into the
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
                new SqlStatement(Subtree, parameters => parameters.Write(1, root)),
                static row => new Category(row.GetValue<int>(0), row.IsNull(1) ? null : row.GetValue<string>(1))));

        public ValueTask<int> HideCategoriesUnder(int root, string editor) =>
            session.ExecuteWriteAsync(new SqlStatement(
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

## Unit Names

The build also refuses, at the line that writes it, a name that the database or C# cannot take:

| Code | Case |
| --- | --- |
| `ORM028` | Two members of one result, shape, `returning` list or entity with one C# name, such as `a_b` and `aB` |
| `ORM115` | A member or unit whose name leaves no C# name (`_`), is one a record already has (`equals`, `get_type`, `clone`), or is the name of the type that holds it. The members of a type that `into` names need only a C# name |
| `ORM116` | A column called `ctid`, `xmin`, `xmax`, `cmin`, `cmax` or `tableoid`, which PostgreSQL adds to every table |
| `ORM131` | Two types of one namespace with one name: an entity, its `<Entity>Binding`, `<Module>Queries`, `<Module>Commands`, the struct of a group, `<Module>SessionValues` where the module declares a `session` value, a `record`, and the records of results and shapes (`<Unit>Result`, and `<Unit>Result<Reference>` for a nested shape) |
| `ORM150` | `select one` or `returning one` of one optional member |

An entity is a class of its own name, so a name that C# keeps (`class`, `int`, `event`, `record`, `file`, `var` and the
like) is `ORM115`, as are `Equals` and `GetHashCode` for an entity with a primary key.

A parameter or a `with` binding may be a C# keyword or a name the generated code uses, but not one that starts with `__`
(`ORM117`). The names of one unit differ from each other, since they share one scope: a parameter or binding with the
name of one before it is `ORM130`. A
unit with a parameter or binding called `cancellationToken` takes its token as `__cancellationToken`.

An entity member, or a reference to one entity, keeps its column when it is renamed:
`version: Int @column("xmin_value")`.
For such a rename `migration create` writes a `todo` with the `rename` in a comment: take the comment out, and the column
stays as it is ([migrations](migrations.md#the-files)).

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
| `c.orders.Count()`, `c.orders.Sum(o => o.total)` | `count(c.orders)`, `sum(from o in c.orders select o.total)` |
| `select a { id, title }` (comma inside `{ … }`) | `select a { id; title }` or one item per line |

Words that are written apart are refused when joined, in any casing, with the spelling to use: `orderby` (`order by`), `orderByDescending`
(`order by … descending`), `thenby` and `thenByDescending` (`order by a, b`), `matchedby` (`matched by`), `notin` (`not in`), `isnull`,
`isnot` and `isnotnull` (`is null`, `is not`, `is not null`). The error is `ORM020`. As names, these words stay free.

See the [migration note](../../tooling/docs/migration-016-predicates.md).
