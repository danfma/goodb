# Naming And Generated Code

GoodbQL is authored in a database-friendly style, while generated C# uses .NET naming conventions.

## Unit Names To Methods

GoodbQL unit names are snake_case:

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String @unique;
  created_at: DateTime;
}
-->

<!-- example:uses user -->
```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

The generated method is PascalCase:

```csharp
session.UserByEmail("ada@example.com")
```

Likewise, `create_user` becomes `CreateUser`.

A [group](advanced-units.md#groups) name is snake_case too. `group old_products` in module `shop` becomes:

| Generated | Name |
| --- | --- |
| The property of the session | `session.OldProducts` |
| The `readonly struct` that holds the units | `OldProductsGroup` |
| The class that declares the property | `ShopGroups` |
| A result type of its unit `by_name` | `OldProductsByNameResult` |

## Entities And Members

Entities are authored as PascalCase:

```goql
entity User {
  created_at: DateTime
}
```

Members are authored as snake_case and generated as PascalCase C# members:

```csharp
user.CreatedAt
```

## Namespaces

Generated namespaces are derived from:

```text
PascalCaseEachPart(RootNamespace + schema folders + module)
```

A folder whose name is no C# identifier still gives one, much as MSBuild does for the default root namespace of a project:
each character an identifier cannot hold becomes `_`, and a part that would start with a digit starts with `_`. So the files
of `my folder (x)/` are in `….MyFolder_x_.<Module>`, and those of `2024/` in `…._2024.<Module>`. A space, `_` and `-` only
separate words, as in any name, and a dot separates two parts of the namespace. Two folders that come to one name share the
namespace.

A part that is a reserved word of C#, such as the second one of a folder `a.class/`, is escaped: the namespace is
`….A.@class.<Module>`.

The schema folders are those the file has in the project folder. A file from outside of it, such as one that two projects
share, has the folders of its `Link`:

```xml
<AdditionalFiles Include="../Shared/billing.goql" Link="Shared/billing.goql" />
```

is in `<RootNamespace>.Shared.Billing`, for a module `billing`. Without a `Link`, or with one that is an absolute path or
leaves the project with `..`, it is in `<RootNamespace>.Billing`: the folders of the machine are never part of a
namespace. The Goodb packages make `Link` visible to the generator; a project that refers to the generator by itself
declares `<CompilerVisibleItemMetadata Include="AdditionalFiles" MetadataName="Link" />`.

A project opened through a symbolic link may list a file by its real path, which the compiler then has beside the one the
package adds. The generator reads no disk, so it takes a file from outside of the project folder for one of the project
when both have the same text, the outside path ends with the path of the other in the project, and no `Link` puts it
elsewhere. It is read once, with the namespace of its place in the project. With `EnableDefaultGoodbItems=false` there is
only the real path, which is one from outside.

The Getting started project uses:

```csharp
using HelloGoodb.Schema.App;
```

Two modules whose names come to one C# namespace, such as `app_x` and `appX` in one folder, cannot both declare an entity
of one name (`ORM131`).

## Accessibility Of The Generated Types

The generated types are `public`. A project that keeps its persistence in one assembly makes them `internal`:

```xml
<PropertyGroup>
  <GoodbAccessibility>internal</GoodbAccessibility>   <!-- public, the default, or internal -->
</PropertyGroup>
```

It holds for every type that is generated: entities, keys, result records, session values, groups and the classes of
queries, mutations and groups. Their members stay `public`, which in an `internal` type means: seen by the assembly.
Another value is the error `ORM495`.

The part of a `partial` type that you write says `internal` or no accessibility; `public partial class User` is then the C#
error `CS0262`. `goodb migration` works as before.

A type of yours that `into` or `@csharp` names may be `public` or `internal` when the generated types are `internal`. With
`public` ones it has to be `public`: C# refuses an `internal` one where a generated member shows it (`CS0050`, `CS0051`,
`CS0053`). A separate `converter:` class of `@csharp` is called only inside generated method bodies, so it may be
`internal` in the same assembly even when the generated types are `public`. A `public` record of yours cannot have a
generated type that is `internal` in a member, for the same reason.

Another assembly that used the types needs them `public`, or an `InternalsVisibleTo`.

The property is of each project: a library with a schema and the application that uses it say it for themselves. The Goodb
packages make it visible to the generator; a project that refers to the generator by itself declares
`<CompilerVisibleProperty Include="GoodbAccessibility" />`.

## Query Results

`select u` returns full immutable entities, in a list. `select one u` returns one of them or `null`
([one row at most](queries.md#one-row-at-most-select-one)):

<!-- example:uses user -->
```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

`select { ... }` returns a distinct projection type with exactly the selected members:

<!-- example:uses user -->
```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  select {
    u.id
    u.email
  }
}
```

That projection is not a partially-loaded `User`.

The records of the results are `partial`, as the entities are, so a project may add members to them. Declare the part in the
generated namespace of the module. An `extension` block of C# 14 adds members without a part, also from another project:

```csharp
namespace MyApp.Schema.App;

public sealed partial record UserContactsResult
{
    public string Label => $"{Id}: {Email}";
}

public static class UserContactsExtensions
{
    extension(UserContactsResult contact)
    {
        public bool IsExample => contact.Email.EndsWith("@example.org", StringComparison.Ordinal);
    }
}
```

A member may have the type of the user that a [scalar with `@csharp`](custom-types-and-database-features.md#types-of-your-own-in-c) names.

## Mutation Results

Mutation result inference depends on whether `returning` is written:

- Without `returning`: affected-row count (`ValueTask<int>`) for every command (`insert`, `update`, `delete`, list `insert`, and `matched by … else`). No `RETURNING` clause is emitted.
- `returning alias`: full entity shape.
- `returning alias.member`, or another value of the row alone: scalar shape.
- `returning { ... }`: projection shape, with the names, the types and the nullability of a `select { ... }` of the same.

On `update` and `delete` the result is a list of these shapes, with every row that changed, and with `returning one` it is one nullable shape. On `else discard` and conditional
`else update … if` (without `else keep`) it is nullable too. `null` means that no row matched ([Returning](mutations.md#returning)). In a `with` binding, an `insert` without `returning` still binds the inserted primary key.

## Generated SQL Readability

Generated methods carry build-time SQL in C# raw string literals. This keeps quoted identifiers readable in generated code:

```csharp
var statement = new global::Goodb.Abstractions.Querying.SqlStatement(
    """
    SELECT "id", "email" FROM "app"."user" WHERE "email" = $1
    """,
    writer => writer.Write(1, email));
```

The raw string syntax changes the generated C# literal form, not the SQL value.

A project of [one database](custom-types-and-database-features.md#the-databases-of-a-project) has the SQL in the method
that runs it, as above. In a project of both, the file of the methods has none: `AppQueries.app.g.cs` takes each text from
`AppQueries.app.PostgreSql.g.cs` or `AppQueries.app.Sqlite.g.cs`, by the database of the session. The same holds for
mutations and for the classes that create the tables.
