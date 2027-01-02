# Capability Status

Goodb is **alpha** pre-release software: the language and API still change between versions. This page says what exists in the repository today and what does not.

## Labels

- **Implemented**: Present in current source and covered by its tests.
- **Partial**: Present, with the limits the notes say.
- **Planned**: Intended, not yet implemented.
- **Deferred**: Intentionally left out of the current scope.

## Schema

| Capability | Status | Notes |
| --- | --- | --- |
| Entities, value types, optional members, references and collections in `.goql` files | **Implemented** | See the [schema basics](guides/schema-basics.md). A `List` has its `order` or its `index`, the member that keeps the position of each element and that an insert fills, and a `Map` its `key`, written in parentheses after the type, with `owner` where the element refers back more than once. A `Set` is an `IReadOnlySet` over the key of its elements; `Bag` is a list without an order. A shape may take one member of the elements. |
| Collections of values (`Set<String>`, `Map<String, String>`) as a column of their owner | **Implemented** | See the [schema guide](guides/references-and-collections.md#collections-of-values). Read, written by one statement, and searched on PostgreSQL and SQLite. Optional ones and reading one item do not exist yet. |
| Collections of values with a table of their own (`table:`), `record` items in a `List` or a `Map` | **Implemented** | See the [schema guide](guides/references-and-collections.md#collections-with-a-table-of-their-own). PostgreSQL and SQLite, migrations included. Many-to-many, a `Set` of a `record` and reading one item (`map[key]`) of such a table do not exist yet. |
| Constraints (`primary`, `concurrency`, `unique`, `check`, bounds, lengths, allowed values), composite ones included | **Implemented** | Goodb counts a `concurrency` member: 0 at the insert, `+ 1` in every `update`. The condition on the version stays in the `where` of the mutation. |
| Checks written in SQL (`language: "sql"`), and checks of one database (`@postgres::check`, `@sqlite::check`) | **Implemented** | See the [schema guide](guides/types-and-constraints.md#checks-written-in-sql). Goodb does not read the SQL; none on a `scalar`. |
| Custom scalars and abstract entities (`extending`) | **Implemented** | |
| `alias` and `trait` | **Implemented** | Reading an abstract entity and other layouts of its tables do not exist yet. |
| Names across files and modules (`module.Name`) | **Implemented** | A name is looked for in its module, then in the whole project. See the [schema guide](guides/schema-basics.md#names-across-files-and-modules). |
| `view`: a query that the database keeps and that is read as an entity | **Implemented** | On PostgreSQL 15 or later, `WITH (security_invoker = true)`, and on SQLite; `EnsureCreated` and migrations make them. See [views](guides/queries.md#views). |
| `@materialized` and `refresh`: a view that keeps its rows | **Implemented** | On PostgreSQL, with the indexes of its `rules`; a plain view on SQLite, where `refresh` sends nothing. Not over an entity with a policy. See [the guide](guides/queries.md#views-that-keep-their-rows-materialized). |
| `external view`: a view that the project does not own | **Implemented** | Read as a view, never written, made, altered or dropped; `apply`, `status` and `baseline` check that it is a view with its columns, and `status` warns when it leaves a policy behind. See the [schema guide](guides/custom-types-and-database-features.md#external-views). |
| `external entity`: a table that the project does not own | **Implemented** | Never created, altered or dropped; `apply`, `status` and `baseline` check its columns. See the [schema guide](guides/custom-types-and-database-features.md#external-entities). |
| Foreign keys | **Implemented** | For references to an entity with a key of one column or of several, whose parts may be shared with members of the owner. |
| `Json` and `JsonText` | **Implemented** | |
| Generated types as `internal` (`GoodbAccessibility`) | **Implemented** | For the whole project; see [naming and generated code](guides/naming-and-generated-code.md#accessibility-of-the-generated-types). |
| Indexes (`@index`, partial unique indexes, `@postgres::index`) | **Partial** | See [indexes](guides/types-and-constraints.md#indexes). Operator classes, expressions, `nulls first/last` and `CREATE INDEX CONCURRENTLY` do not exist. |
| Periods that do not overlap (`postgres::no_overlap`) | **Implemented** | PostgreSQL alone. A query does not use the period in the index. See [periods](guides/types-and-constraints.md#periods-that-do-not-overlap). |
| Schemas, tables and columns under names of your choosing | **Implemented** | See [existing databases](guides/existing-databases.md). |
| Spatial types | **Planned** | `Goodb.Spatial.PostgreSql` is not published yet. |

## Queries And Writes

| Capability | Status | Notes |
| --- | --- | --- |
| `query` and `mutation` units, `group`, `with` bindings, `returning` | **Implemented** | See [queries](guides/queries.md) and [mutations](guides/mutations.md). The `where` of an `update` and of a `delete` takes `any(from …)` and `all(from …)`, and the `set` of an `update` each aggregate over a query. |
| Predicates, arithmetic, text operations, choices (`??`, `? :`), membership | **Implemented** | Type-checked at build time. |
| One row at most (`select one`, `returning one`) | **Implemented** | Proved by the build, by a key or a `take 1`. See [the guide](guides/queries.md#one-row-at-most-select-one). |
| Parameters by name, `where … when`, `order by`, `skip` and `take` | **Implemented** | |
| The first rows of each key (`pick n per key`) | **Implemented** | See [the guide](guides/queries.md#the-first-rows-of-each-key). |
| Writing a missing value: `name: Type?` parameters and `null` in an assignment | **Implemented** | See [writing a missing value](guides/mutations.md#writing-a-missing-value). A `Type?` parameter is not compared in a `where`, and no collection parameter is `?`. |
| Shapes, nested references and collections, backlinks, `into` your own types, for the root and each nested object | **Implemented** | One statement for each query. |
| Upsert (`insert … matched by … else update \| keep \| discard`, `same`/`except`, `if`, and `update … matched by … else insert`) | **Implemented** | |
| Row locks in a query (`lock j to delete`, `update`, `read` or `keep`, with `skip locked` or `nowait`) | **Partial** | PostgreSQL only, inside a transaction. A `where` may ask `any` and `all`. Not with `skip`, `distinct`, `group` or other aggregates. See [row locks](guides/shapes-joins-and-subqueries.md#row-locks). |
| `let`, `join`, queries in parentheses and aggregates (`any`, `all`, `count`, `sum`, `average`, `min`, `max`) | **Implemented** | One member of each item also as `sum(c.orders.each.total)`. |
| Queries without `from` (several results or a single value in one round trip) | **Implemented** | Returns `ValueTask<T>` (`ValueTask<{Unit}Result>` or the value) from one SQL statement and one snapshot, with `let`, `into`, optional filters, `group`, `session.` and policies. See [several results without `from`](guides/shapes-joins-and-subqueries.md#several-results-without-from). |
| One list from several queries (`from e in (…) also (…)`) | **Implemented** | `UNION ALL` in one statement, with members matched by name, and a `let` of a query before `from`. See [one list from several queries](guides/shapes-joins-and-subqueries.md#one-list-from-several-queries). |
| Grouping (`group … by … into g`) | **Implemented** | Compiles `GROUP BY`, `HAVING`, `FILTER (WHERE …)`, and `COUNT(DISTINCT …) FILTER (WHERE …)` on PostgreSQL and SQLite, with `group { … }` for joins and pre-group `let`. See [grouping](guides/shapes-joins-and-subqueries.md#grouping). |
| Records as parameters, and an insert from a list of them (`insert … from row in list`) | **Implemented** | One statement on PostgreSQL and SQLite. See [the guide](guides/mutations.md#an-insert-from-a-list). A record as a member of an entity, and unions of records, do not exist. |

## Runtime, Providers And Tools

| Capability | Status | Notes |
| --- | --- | --- |
| .NET 10 / C# 14, SQL fixed at build time, Native AOT | **Implemented** | Verified under Native AOT in CI. |
| Applications for .NET 11 | **Implemented** | With the same packages, built for `net10.0`; CI publishes one with Native AOT and creates its migration. |
| PostgreSQL provider | **Implemented** | |
| SQLite provider | **Implemented** | The same units run on both; see the guides for where the databases differ. |
| The `Bytes` value type | **Implemented** | On PostgreSQL and SQLite; no literals, order or streaming. See [the schema guide](guides/types-and-constraints.md#bytes). |
| SQL of your own | **Implemented** | A session runs it with a typed result; the build does not check it. See [the guide](guides/advanced-units.md#sql-of-your-own). |
| Sessions and explicit transactions | **Implemented** | With an isolation level, and for reading alone, where asked for. See [sessions and transactions](guides/sessions-and-transactions.md). |
| `atomic` blocks, as a transaction or a checkpoint | **Implemented** | Several commands are not all or nothing without one. See [all or nothing](guides/sessions-and-transactions.md#all-or-nothing-atomic). |
| The statements of a mutation in one round trip | **Partial** | PostgreSQL, for the statements that need no value from the database between them; SQLite runs them one by one. See [sessions and transactions](guides/sessions-and-transactions.md). |
| Functions of the database with PostgreSQL column types | **Implemented** | `@postgres::column_type` on parameters and result. See [the schema guide](guides/custom-types-and-database-features.md#column-types-of-a-function). |
| A length of two bounds, `@length(min, max)` | **Implemented** | One constraint, on `String` and `Bytes`. |
| Defaults that a function of the database gives | **Implemented** | `@default(f())` with a declared function; on SQLite the application registers it. See [the guide](guides/schema-basics.md#a-default-that-a-function-gives). |
| Session values and policies (multi-tenancy) | **Implemented** | PostgreSQL holds them; SQLite runs `postgres::policy` without isolation. One module may declare the tenant of all (`common.session.tenant_id`). The tenant may lead a key of several members, and a policy may be for a role (`to:`), as that of a process that serves every tenant. See [multi-tenancy](guides/multi-tenancy.md). |
| `@pure`, a function that gives the same for the same arguments | **Implemented** | Before a `function` of the database. What calls only such functions is written where it is read, so an index serves it; `migration status` warns of one that PostgreSQL has as `VOLATILE`. See [the guide](guides/custom-types-and-database-features.md#a-pure-function). |
| Functions that give nothing, called alone in a mutation | **Implemented** | `function f(…) = "…"` without a type. A lock of a transaction of PostgreSQL needs one. See [the guide](guides/mutations.md#calling-a-function-that-gives-nothing). |
| Functions written in GoodbQL | **Implemented** | `function name(…) { … }`: the build writes the body where it is called, on both databases. The body reads no rows. See [the guide](guides/advanced-units.md#functions-with-a-body). |
| Computed members of types and rows | **Implemented** | `extension Date { quarter { … } }`: the build writes the body where the member is read. So for a value type, a `scalar`, an entity, a `trait` and a `view`. An index may be over one of a row, and with `@stored` the table [keeps it in a column](guides/types-and-constraints.md#a-computed-member-that-the-table-keeps). See [the guide](guides/advanced-units.md#computed-members-of-a-type). |
| Logging the SQL through `Microsoft.Extensions.Logging` | **Implemented** | Category `Goodb.Sql`; values of parameters only when asked for. See [logging the SQL](guides/sessions-and-transactions.md#logging-the-sql). |
| A session over a connection and a transaction of the application | **Implemented** | PostgreSQL and SQLite; a unit inside it is a savepoint. See [a transaction that is already open](guides/sessions-and-transactions.md#in-a-transaction-that-is-already-open). |
| `EnsureCreated` | **Implemented** | Creates what is missing; it does not change a table that exists. |
| Migrations engine (`Goodb.Migrations`): create, apply, status, script, rebase, lock, baseline, mark | **Implemented** | `.goml` files, on PostgreSQL and SQLite, with data statements (`insert`, `update`, `delete`). Forward only. |
| `goodb` command-line tool | **Implemented** | `create` and `status` read the schema of the compiled project; the other commands work from the migration files. See [migrations](guides/migrations.md). |
| Syntax highlighting for Zed | **Implemented** | See [the language server guide](guides/language-server-zed.md). |
| Language server (`goodb-language-server`) | **Partial** | Diagnostics of the build while a file is written and, in `.goql` files, the colors of the names, go to definition, hover, completion, references, highlights and the outline; no rename, and nothing but diagnostics in migrations. Started by the Zed extension; `Goodb.LanguageServer` is on nuget.org from `0.1.0-alpha.2`. See [the guide](guides/language-server-zed.md). |
| Benchmarks against other data access libraries | **Implemented** | See [benchmarks](benchmarks/index.md). |
| NuGet packages | **Implemented** | Published on nuget.org as alpha pre-releases (`Goodb.Provider.PostgreSql`, `Goodb.Provider.Sqlite`, `Goodb.Core`, `Goodb.Abstractions`, `Goodb.SourceGeneration`, `Goodb.Tool`, `Goodb.Migrations`, `Goodb.Language`). `Goodb.LanguageServer` is there from `0.1.0-alpha.2`, and `Goodb.Spatial.PostgreSql` is not published yet; verified as packages in CI. |
| NMemory provider | **Not planned** | Considered: it has no SQL, and what imitates PostgreSQL is not PostgreSQL. To test, see [testing](guides/testing.md). |

For repository build and test commands, see [Contribute](contributing/index.md).
