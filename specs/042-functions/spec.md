# Feature 042: Functions of the database

A schema declares a function that the database has, and units call it. The build checks the types; the database runs it.

```
module app;

function unaccent(value: String): String = "public.unaccent";
function similarity(left: String, right: String?): Double? = postgres::"public.similarity", sqlite::"similarity";

query by_name(name: String) {
    from u in User
    where unaccent(u.name) == unaccent(name)
    order by unaccent(u.name)
    select { u.id, plain = unaccent(u.name) }
}
```

## Declaration

```
function  := 'function' name '(' (parameter (',' parameter)*)? ')' ':' type '?'? '=' target (',' target)* ';'
parameter := name ':' type '?'?
target    := (database '::')? string
database  := 'postgres' | 'sqlite'
```

- **FR-001**: A function is declared at the level of a module, and every file of the module sees it.
- **FR-002**: A parameter is a value type (or an `alias` of one), followed by `?` where it takes null. A required value
  collection (`Set<T>`, `List<T>`, `Bag<T>`, `Map<K, V>`, [037](../037-value-collections/spec.md)) is allowed, with no
  `?`. The result is a value type, followed by `?` when it may be null. A `scalar`, an entity or a collection result is
  refused (`ORM370`).
- **FR-003**: The text is the name of the function in the database: `name`, or `schema.name`. Each part is **quoted as an
  identifier**; nothing of the text is SQL. An empty part, more than one `.`, a control character, a separator of lines (U+2028, U+2029) or a part longer than
  63 bytes in UTF-8 (PostgreSQL would cut it and call another function) is `ORM370`. The case is kept.
- **FR-004**: `database::"name"` is a name in that database only, as `postgres::sql` is a block of that database only
  ([038](../038-annotations-after/spec.md)). A declaration has either one name without a database, or one or more names
  with one, each database once; anything else is `ORM370`, and a word that is no database is `ORM380`, as before a block or an
  annotation. Neither word is reserved.
- **FR-005**: SQLite has no schemas, so `"schema.name"` without a database is a name for PostgreSQL alone, and
  `sqlite::"schema.name"` is `ORM370`.
- **FR-006**: A unit that calls a function with no name for the database of its session throws `NotSupportedException`
  when it is called, before any statement runs. Nothing is reported by the build.
- **FR-007**: A name is taken (`ORM371`) when it is `std`, a word of the language, the name of another function, of an
  `alias` or of a unit of the module; so is any function of a module called `std`. A row, a `let`, a lambda or a parameter
  of a unit of the module cannot take the name of a function of the module either (`ORM064`, as any name that
  the unit cannot declare).
- **FR-008**: A function takes no annotation.

`goodb` does not create the function. A migration does, in a `postgres::sql` block; `migration create` neither writes nor
compares functions. A function that is not there is an error of the database, and the exception of the provider reaches
the caller as it is.

## Calls

- **FR-009**: `name(args)` calls a function of the module of the unit; `module::name(args)` one of another module. A name
  that no module declares that way is `ORM372`, which names the module that has it.
- **FR-010**: A call is an expression of the declared type, anywhere an expression is: `where`, `select`, `order by`, `let`,
  `join … on`, aggregates, shapes, the values of an `insert` or an `update`, and arguments of other calls. It can be null
  when the result has `?`, and then `??`, `is null` and `is not null` take it.
- **FR-011**: An argument is an expression, converted to the type of its parameter as C# converts without a cast. An
  argument that can be null goes only to a parameter with `?`. The wrong number, type or nullness is `ORM373`. A value of
  the caller is **bound**; it is never written into the text.
- **FR-012**: PostgreSQL is told the declared type of every argument that is not a parameter
  (`CAST(… AS smallint)`), so that it finds the function that was declared. A column is cast too: that of a derived table
  may hold what another function or an aggregate gave, in a wider type.
- **FR-013**: A call is refused in `@check` and `@default` (`ORM374`): the database asks there for what the declaration
  does not say (that the function is immutable). A call is not for `@policy` either. Feature 066 takes the call in
  `@default`, which asks for no such thing.

## A query without `from`

```
query next_number(seq: String) { select next_number_of(seq) }
query clock(seq: String) { select { number = next_number_of(seq), name = unaccent(seq) } }
```

- **FR-014**: A query whose body is one `select`, without `from`, selects calls and gives one row. `select f(…)` gives the
  value of the call (`ValueTask<T>`, or `<T?>`); `select { name = f(…), … }` gives a record `{Unit}Result`. Feature
  [056](../056-several-results/spec.md) lets it select other values as well, and says what is `ORM375`. A function that
  gives several rows, or none, against its declaration makes the method throw `InvalidOperationException`.

## SQLite

A function on SQLite is one that the program registers on each connection:

```csharp
var sessions = GoodbSqlite.CreateSessionFactory(
    connectionString,
    new SqliteOptions
    {
        ConfigureConnection = connection =>
            connection.CreateFunction("unaccent", (string value) => Unaccent(value), isDeterministic: true),
    }
);
```

It receives and returns values as SQLite stores them ([guide](../../docs/guides/custom-types-and-database-features.md#functions-of-the-database)).

## Out of scope

Functions that return rows, aggregates of the user, procedures, operators, named or default arguments, overloads.

`INativeFunctionCatalog` and `NativeFunctionSignature` (`Goodb.Abstractions.Native`) are **removed**: nothing used them, and
a catalogue read at run time cannot type a call that the build checks.

## Diagnostics

| Code | Reports |
|---|---|
| `ORM370` | A declaration that cannot be read or used |
| `ORM371` | A name that is taken |
| `ORM372` | A function that is not declared |
| `ORM373` | Arguments that do not fit the parameters |
| `ORM374` | A call where none is allowed |
| `ORM375` | A query without `from` that uses what belongs to rows ([056](../056-several-results/spec.md)) |
