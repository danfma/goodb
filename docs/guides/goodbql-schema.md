# GoodbQL Schema Guide

GoodbQL schema files use the `.goql` extension. They describe modules, entities, scalar members, references, relationship collections, primary keys, and concurrency members.

## Module

```dql
module app;
```

A module maps to a database schema and contributes to the generated namespace. With a root namespace and schema folder, generated code uses a PascalCase namespace path.

### Same Names In Several Modules

Two modules may declare entities of the same name. A name then means the entity of the module that uses it:

- A query, a mutation and each of its `with` bindings read the entity of their file's `module`.
- A reference points to the entity of its own module. A reference reaches only entities declared in the same file (`ORM002`).
- A unit whose module has no entity of that name gets the entity of the one module that declares it. When several do, the build
  fails (`ORM043`) and names them: write the unit in the module whose entity it means.

## Entity

```dql
entity User {
  id: uuid primary;
  email: str;
  created_at: datetime;
  bio: str?;
  posts: Set<Post>;
  version: int concurrency;
}
```

Entity names are PascalCase. Member names are snake_case in GoodbQL and become PascalCase members in generated C#.

## Member Syntax

Members use:

```dql
name: TypeExpr;
```

By default, value members are required. Add `?` to mark an optional value:

```dql
bio: str?;
```

The sample schema uses scalar types such as `uuid`, `str`, `datetime`, and `int`.

## JSON

Two types hold a JSON document. Both are `string` in C#, and both take any valid document:

| | `Json` | `JsonText` |
| --- | --- | --- |
| PostgreSQL column | `jsonb` | `json` |
| SQLite column | `TEXT` | `TEXT` |
| Gives back the exact text | On SQLite only: PostgreSQL reorders keys and drops spacing and repeated keys | Yes |
| `==` and `!=` in filters | Yes | No (`ORM041`) |
| `unique`, `one_of`, `check` with `==` or `!=` | Yes | No (`ORM030`) |
| Sorting, `<`, `>` (`ORM041`), `primary`, `concurrency` (`ORM030`) | No | No |

Use `Json` unless the text itself matters, as in a signed payload or an audit record. On SQLite `==` compares the text of a `Json`, so the
same document with its keys in another order is different.

## Primary Keys And Concurrency

```dql
id: uuid primary;
version: int concurrency;
```

The primary member is the entity identity. A concurrency member participates in optimistic concurrency behavior for write paths.

## References

A single reference is written as the target entity type:

```dql
author: User;
```

Generated entities use explicit relationship load-state types, such as `Ref<T>`, so a relationship can be unloaded without pretending to be present.

## Collections

Relationship collections use collection type expressions:

```dql
posts: Set<Post>;
```

The designed relationship collection families are:

- `Set<T>` for unordered unique relationships.
- `List<T>` for ordered relationships.
- `Bag<T>` for unordered relationships that may contain duplicates.
- `Map<K, V>` for keyed relationships.

Generated relationship members use corresponding `RefSet<T>`, `RefList<T>`, `RefBag<T>`, and `RefMap<TKey, TValue>` load-state types.

## Current Sample

```dql
module app;

entity User {
  id: uuid primary;
  email: str;
  created_at: datetime;
  bio: str?;
  posts: Set<Post>;
  version: int concurrency;
}

entity Post {
  id: uuid primary;
  title: str;
  author: User;
}
```

This is copied from `samples/Goodb.Sample.Quickstart/schema/app.goql`.
