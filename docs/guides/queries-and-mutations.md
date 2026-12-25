# Queries And Mutations

GoodbQL unit files use the `.goql` extension. They contain read `query` units and write `mutation` units.

The current grammar is a LINQ/SQL-style syntax with explicit aliases, alias-qualified members, brace-delimited blocks, and C#/TypeScript-style operators.

## Query

```dql
query users_by_email(email: string) {
  from User u
  where u.email == email
  select u
}
```

Query clause order is:

```text
from -> where? -> order by* -> select
```

Members must be alias-qualified, such as `u.email`. Leading-dot members like `.email` are not valid.

## Projection Query

```dql
query user_contacts(since: datetime) {
  from User u
  where u.created_at >= since
  order by u.email asc
  select {
    u.id
    u.email
  }
}
```

`select u` returns full entities. `select { ... }` returns a distinct generated projection type with exactly the selected members.

## Shape Query

A shape selects an object with its relationships, in one round trip. Braces after a reference or a collection choose its members:

```dql
query article_with_tags(id: Uuid) {
  from Article a
  where a.id == id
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
- A shape is nested at most 32 deep, and a member path such as `a.writer.name` has at most 32 members after the alias
  (`ORM001`).
- An element can select references at any depth, but not another collection (`ORM037`).
- The collection's entity needs one reference back to the owner, such as `Tag.article`: without any (`ORM038`) or with several
  (`ORM039`), its elements cannot be told.
- A filter may navigate references, as in `where a.writer.name == name`, whether or not the shape selects them. An `optional`
  parameter cannot be used yet in the filter of a query with a shape, a composition or a navigated filter (`ORM040`).

A composition such as `select { title = a.title, editor = a.editor.name }` reads through references too. When `editor` is optional, the
member is null for a row without one, so a record named in `into` has to declare it as nullable.

## Into A Type Of Your Own

A composition may build a type you declare, such as a record of your application layer:

```dql
query article_feed(id: Uuid) {
  from Article a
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

Only a composition takes `into`: after a `select` of an entity, of members or of a shape it is a build error (`ORM059`).

## Mutation

```dql
mutation create_user(id: uuid, email: string, created_at: datetime, version: int) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
    u.version = version
  }
}
```

Mutations support `insert`, `update`, and `delete` command forms. Assignment uses single `=` inside insert/set bodies. Comparisons use `==`, `!=`, `<`, `<=`, `>`, and `>=`.

The `where` of an `update` or `delete` compares members of the entity itself. A filter through a reference, such as
`where p.author.email == email`, is a build error (`ORM042`): query the keys of the rows
to change first, then run a mutation that filters by key for each one. A transaction makes those writes atomic, but by
default it does not stop another session from changing the rows between the query and the writes.

A parameter of a mutation is required. `optional` is a build error (`ORM059`): leaving an assignment or a condition out
of the statement when a value is absent is not supported yet.

A write that a database would refuse is a build error: an empty `insert` or `set` block (`ORM059`), a member assigned
twice (`ORM028`), a function other than `std::now()` (`ORM059`), and an `insert` that leaves out a required member or
reference (`ORM026`). Required means not marked `?`; only a `concurrency` member has a default. The build knows only
what the schema declares, so `ORM026` also applies where an existing database gives the column a default or generates
it as an identity: such a member cannot be left out of an `insert` yet.

## Returning

`returning` controls mutation result shape:

```dql
mutation create_user_id(id: uuid, email: string, created_at: datetime, version: int) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
    u.version = version
  }
  returning u.id
}
```

Result shapes mirror query shapes:

- `returning u` returns the entity.
- `returning u.id` returns a scalar.
- `returning { u.id, u.email }` returns a projection.

## With Value Flow

The current source and sample include `with` value flow for binding a command result and reusing it in a later command:

```dql
mutation create_user_with_post(
  uid: uuid, email: string, created_at: datetime, version: int, pid: uuid, title: string) {
  with u = (insert User x {
    x.id = uid
    x.email = email
    x.created_at = created_at
    x.version = version
  })
  insert Post p {
    p.id = pid
    p.title = title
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

This is the current form used in the sample. Older SpecKit notes may refer to "multi-command" wording; the current decided shape is `with` binding plus a terminal command/result.

## Groups

`group` gathers units under one property of the session:

```goodbql
group products {
  query by_id(id: Int) {
    from Product p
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
| `ORM131` | Two types of one namespace with one name: an entity, its `<Entity>Binding`, `<Module>Queries`, `<Module>Commands`, the struct of a group, and the records of results and shapes (`<Unit>Result`, and `<Unit>Result<Reference>` for a nested shape) |

An entity is a class of its own name, so a name that C# keeps (`class`, `int`, `event`, `record`, `file`, `var` and the
like) is `ORM115`, as are `Equals` and `GetHashCode` for an entity with a primary key.

A parameter or a `with` binding may be a C# keyword or a name the generated code uses, but not one that starts with `__`
(`ORM117`). The names of one unit differ from each other, since they share one scope: a parameter or binding with the
name of one before it is `ORM130`. A
unit with a parameter or binding called `cancellationToken` takes its token as `__cancellationToken`.

An entity member, or a reference to one entity, keeps its column when it is renamed:
`version: Int { annotation column("xmin_value"); }`.

## Parameters In A Filter

A parameter compared in `where` has a type that compares with the member on both databases, or the unit is `ORM058`
(`ORM048` for a `DateTime` with a `LocalDateTime`): the member's own type, any number with a number, and `String` and
`Char` with each other and with `Json` and `JsonText`. A `Json` member also takes a `String` or `Char` that holds a JSON
document. This is wider than what an assignment takes: `a.count == x` accepts a `Long` for an `Int`.

## Operators

Implemented:

- `==`
- `!=`
- `<`, `<=`, `>`, `>=`
- `&&`
- `=` for assignment inside write bodies

Deferred:

- `||`
- `!`

The parser currently reports `||` and `!` as unsupported.

## Removed Forms

Do not use the old `002` forms:

```text
command Name(...) = ...;
query Name(...) = ...;
.email
:=
and / or / not
:: / ->
```

Use `query`, `mutation`, explicit aliases, alias-qualified members, symbolic operators, and brace-delimited blocks instead.
