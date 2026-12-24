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
