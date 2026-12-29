<!-- SPECKIT START -->
For additional context about technologies, project structure, conventions, and
important decisions for the migrations, read `specs/031-migration-language/plan.md` and its `spec.md`.

**Feature 031 – Migration Language** (`specs/031-migration-language/spec.md`): migrations are `.goml` files
(`migrations/0001_*.goml`) with a `migrations.lock`, applied by name to PostgreSQL and SQLite. `migration create` compares
the text of the `.goql` files that the generator registers (`SchemaSnapshot.Sources`) with the replay of the files; `apply`,
`status`, `script`, `rebase`, `lock`, `baseline` and `mark` are the other commands. **Forward-only**; nothing is dropped
unless a file says so, and then only with `--allow-destructive`. The engine is `Goodb.Migrations`, with no public types;
`Goodb.Tool` is its command line (**ConsoleAppFramework**). It replaced the JSON artifacts of feature 014. The background
plans below remain completed-feature context:

**Feature 013 – Showcase Samples** re-introduces the two removed samples (`Todo`, `Scheduling`) as a
**single TUnit functional-test project** `tests/Goodb.FunctionalTests` that doubles as the project's
own regression suite (gates CI). The two domains are separate GoodbQL **modules** under one `Domain/`
folder → generated `Goodb.FunctionalTests.Domain.Todo` / `…Domain.Scheduling` (+ user-owned `into`
records); a shared `Infra` namespace holds **one** PostgreSQL **Testcontainers** fixture
(`GoodbPostgres.EnsureCreatedAsync` applies both modules → one DB, two schemas); per-domain
`UseCases/Todo` + `UseCases/Scheduling` hold the named `[Test]` methods. Each capability is a use-case
test that manipulates real data and asserts the outcome — including constraint violations **rejected**
by the live DB (`Throws(...)` → `IsTrue()`). **PostgreSQL-only** (Docker required), mirroring
`tests/Goodb.Providers.ConformanceTests` (ProviderHarness, csproj item groups, assert style);
web/ASP.NET dropped; `samples/Goodb.Sample.Quickstart` console preserved (current syntax). Coverage
emphasizes 009 shapes (to-one/to-many/nested, `into`, backlinks, `with`) and 012
constraints/custom-scalars/inheritance, which have no living example. The project sets
`IsAotCompatible=false` (Testcontainers/Npgsql not AOT; the AOT guarantee stays covered by
`Goodb.Aot.SmokeTests`). Registered in `Goodb.slnx` under `/tests/`; picked up by existing `dotnet
test --solution` CI; stale `samples/Goodb.Sample.TodoApi`/`SchedulingApi` remnants removed; README
"A Small Taste" updated to current syntax. The background plans below remain completed-feature context:

**Feature 076 – Foreign Keys** (`specs/076-foreign-keys/spec.md`): `@foreign_key(…) -> Target(…)` is a constraint alone
(`EntityModel.ForeignKeys`, `ForeignKeySides`, `ORM558`–`563`), reusing `ForeignKeyDeleteRule` (`Restrict` added) and
`ForeignKeyReview`. A `ForeignKeyDef` with `IsDeclared` has no member, so migrations match it by columns, target and rule.

**Feature 081 – Explicit Streams and Counting Inserts** (`specs/081-explicit-streams/spec.md`): a `query` with `from` returns `ValueTask<IReadOnlyList<T>>` via `ISession.QueryListAsync`/`IDbSession.QueryListAsync` (no boxing or copy), and `stream query` returns `IAsyncEnumerable<T>` (`ORM584` on rowless query or mutation; `stream` stays free as a name). Plain `insert` without `returning` (including `else discard`/`else update`/`else update … if`) returns `ValueTask<int>` and emits no `RETURNING` (no `SELECT` privilege/policy); `with` bindings of `insert` still return the PK. `tooling/convert-annotations --explicit-streams` rewrites `.goql`/`.cs`/`.md` files idempotently so existing C# compiles unchanged.

**Feature 084 – `@when_deleted(delete | null)`** (`specs/084-when-deleted/spec.md`): to-one references take `@when_deleted(delete)` (`ON DELETE CASCADE`) or `@when_deleted(null)` (`ON DELETE SET NULL`, or `SET NULL (own_cols)` on PostgreSQL 15+ when sharing owner columns, requiring `GoodbDatabase=PostgreSql` / `ORM597`; `ORM595`–`596` for invalid arg/target/required/PK). Without it, SQL stays `NO ACTION` byte for byte. Migrations recreate FKs on rule change (SQLite rebuilds with `foreign_keys=OFF` or adds single-column FKs in place); `ForeignKeyReview` in `SchemaReview` reports declared mismatches as `ORM598` (`Diverged`) and undeclared DB rules as warnings only.

**Feature 083 – `matched by … else`** (`specs/083-matched-by/spec.md`): replaces `on conflict` (`ORM105`; `tooling/convert-annotations` rewrites it) with `insert … [matched by … [where …]] { … } else keep | discard | update [same [except …]] [if …] [{ … }] [else keep | discard]` and `update … matched by … { … } else insert [same [except …]] [{ … }]` (both one `INSERT … ON CONFLICT` statement). `SameAssignmentExpander` copies model assignments preserving diagnostic positions; `PostgreSqlRenderer` counts duplicate keys in conditional lists (`ORM590`–`594`). Contextual keywords (`matched`, `same`, `except`, `keep`, `discard`) stay free as names.

**Feature 080 – Insert Results** (`specs/080-insert-results/spec.md`): `returning … order by row` guarantees list order on PostgreSQL (materialized CTE join or `@generated` key order, no `nextval`; unmatched row aborts server-side and throws `InvalidOperationException`) and SQLite (per-item in a transaction/savepoint with duplicate-target pre-check; `ORM578`–`580`, `ORM582`).

**Feature 055 – Records** (`specs/055-records/spec.md`): `record Name [extending Trait] { … }` is a type with members and no
table, of its module over all files (`Parsing/Records`; `struct` is `ORM440`). A mutation takes `Record` and `List<Record>`
parameters, and `insert E a from row in list { … }` is one statement: PostgreSQL `unnest`, SQLite `json_each`
(`InsertedRows`, `RowValueExpr`, `ListInsertEmitter`). `returning` is `ValueTask<IReadOnlyList<T>>` in no promised order (`ORM441`–`445`).

**Feature 056 – Several Results Without `from`** (`specs/056-several-results/spec.md`): a query without `from` selects
collections, aggregates, calls, parameters or `let` values in one statement and one snapshot (`SingleRowSource`,
`RowlessQueryPlanner`), with `into`, `when` in its subqueries, groups, session values and policies. Every one returns `ValueTask<T>`,
those of 042 too; a function that gives several rows, or none, throws.

**Feature 065 – Policies of Roles** (`specs/065-role-policies/spec.md`): `@postgres::policy(true, to: "role")` adds rows
(PostgreSQL joins them with `OR`) and lets a role without session values through; the role is asked for in the batch of
each statement (`RoleGate`), so it costs no round trip and follows `SET ROLE`. The role has to exist (`ORM523`).

**Feature 040 – Parts In Keys** (`specs/040-composite-references/spec.md`): `reference.part` in `@unique`, `@primary` and
`on conflict` is kept as a dotted name (`PartName`), one column; `reference` alone still has the shared ones (`ORM345`).
`EntityColumns.KeyNames` are the names, `KeyMemberNames` the members; a filter on constraint names has to know the dot.

**Feature 069 – Commands of Policies** (`specs/069-policy-commands/spec.md`): `for:` gives a `to:` policy one command. A
statement says the commands it runs on such a table (`StatementCommands`, `PreparedStatement.PolicedCommands`), and a
session without values is asked about each; a new kind of statement has to be added there.

**Feature 066 – Lengths And Defaults** (`specs/066-lengths-and-defaults/spec.md`): `@length(min, max)` is one constraint.
`@default(f())` calls a declared function with literals (`DefaultCall` judges it, `ModuleFunctions` gives each file those it
may call): the statement calls it and the column has it (`ColumnDef.CallDefault`), and migrations declare it with
`create function` (`ORM525`/`ORM526`). Goodb has no function of its own that makes a value in C#. The function is that of the
module where the default is written, or `module.f()` (072, `specs/072-defaults-across`, `DefaultCallModules`).

**Feature 062 – Tenant Keys** (`specs/062-tenant-keys/spec.md`): a member of a key of several parts takes
`@default(session::x)` (`ORM156` for any other default on a key), and a `function` takes `@postgres::column_type` on its
parameters and result: a column of the type is passed as it is, all else is cast, and a typed result is a `StoredColumn`.

**Feature 053 – Batched Commands** (`specs/053-batched-commands/spec.md`): statements of a `with` block that need no value
from the database go in one batch (`StatementRuns`, `CallerValues`; `IDbSession.ExecuteBatchAsync`), one round trip on PostgreSQL.
What has to hold before a statement (policies, `RoleGate`, `AppliedSettings`) holds for all of a batch before its first one runs.
`IDbSession` takes `AdmittedStatement` and `Providers.BatchedStatement`; what `StatementBatch` returns only gives results.
A batch is sent once, and takes no statement after a call took it.

**Feature 070 – Atomic Blocks** (`specs/070-atomic-blocks/spec.md`): Goodb opens no transaction that nobody asked for:
what has to be all or nothing is in `atomic { … }` (`mode: "transaction"`, the default, or `"checkpoint"`, a savepoint that
needs a transaction). `StatementSequenceEmitter` opens them, and `StatementRuns` never batches across a block. One command of
several statements (048) is all or nothing by itself, and what C# finds after a statement ran calls `ISession.ForbidCommit`.

**Feature 060 – Internal Types** (`specs/060-internal-types/spec.md`): `GoodbAccessibility` (`public` or `internal`,
`ORM495`) is the accessibility of every generated type, not of their members (`TypeAccessibility`, in `ProjectSettings`).
A new declaration of a type takes it, and the records of the results are written by `UnitWriter.WriteRecords`.

**Feature 048 – Collection Tables** (`specs/048-collection-tables/spec.md`): `table:` gives a collection of values a table of
its own, which the model holds as an `EntityModel` that no file declares (`CollectionTables`); `record` says the members of an
item. `CollectionStorage` is where a collection is (`Place`), beside `ValueStorage` of 047. Under an owner with a policy the
table has a policy that asks for the row of the owner (`OwnerRowExpr`). `position`, `key` and the reference to
the owner are implicit members of an item, read and never written; `ORM548` is two generated names that are one (`GeneratedNameRules`).
The statements over the items are one batch in a run of its own (`StatementRuns`); an owner with a `for:` policy takes none (`ORM552`).

**Feature 063 – Indexes** (`specs/063-indexes/spec.md`): `@index(…, where:, name:)`, `@postgres::index(using:, include:)` and
`@unique(…, where:)`, which is an index (`EntityModel.Indexes`) and never a constraint, so nothing relies on it; `on
conflict` names a partial one by its members (`ConflictTarget`). `status`, `apply` and `baseline` compare the catalog
(`IndexReview`, `ORM574`), never the text of a condition. `adopt @index(…)` runs nothing (`StatedIndex`): `apply` looks
for the index before its migration (`ORM575`), and `AdoptionRules` refuses one that changes what the index is over.

**Feature 077 – PostgreSQL Alone** (`specs/077-postgres-only/spec.md`): `<GoodbDatabase>PostgreSql</GoodbDatabase>`
(`TargetDatabase`, never taken from the packages) lifts what is told only for SQLite, and writes no SQL of it (ask
`SourceWriter.Renderers`, not `DialectRenderers.All`); migrations alone that only PostgreSQL holds are read for it.

**Feature 082 – Forced Policies** (`specs/082-forced-policies/spec.md`): `@postgres::policy(…, force: true)` emits
`FORCE ROW LEVEL SECURITY` (`ORM583` on `@policy`, `to:`, or non-`true`; inherited by children and collection tables; losing it
needs `--allow-destructive`, without recreating the policy; `PolicyReview` checks `relforcerowsecurity` as `ORM554`). Any PostgreSQL migration with a data statement, fill, or `sql`
block runs with `row_security = off` (DDL-only keeps its text), and `ForceRowSecuritySql` conditionally lifts/restores
`FORCE` only when `relforcerowsecurity` is true and the role does not bypass RLS.

**Feature 041 – Policies** (`specs/041-policies/spec.md`): `session x: T;`, read as `session::x`, and `@postgres::policy(…)`. A
session sends its values with every statement in one batch, and refuses a role that no policy holds. SQLite does not isolate.

**Feature 051 – Existing Connection** (`specs/051-existing-connection/spec.md`): `CreateSession(connection, transaction)` of each
provider leaves both to the caller; `BeginTransactionAsync` is refused there, and a unit is a savepoint (`IDbSession.InCallersTransaction`).

**Feature 061 – SQL Checks** (`specs/061-sql-checks/spec.md`): `@check("…", language: "sql", name: "…")` is SQL that Goodb
does not read (`CheckSql` only keeps it in its parentheses, `ORM500`–`504`; `SqlPieces` is the one reader of the lexical rules
of SQL, for it and for `sql` blocks; the `SqliteTokens` of the rebuild compares texts by itself), and `@postgres::check`/`@sqlite::check` hold in
one database (`ConstraintModel.Database`, `ConstraintDef.IsIn`): what lists the constraints of a database has to ask.

**Feature 067 – Connection Values** (`specs/067-connection-values/spec.md`): `CreateSession(connection, transaction, values)`
writes no setting: `AppliedSettings` compares `current_setting` before every statement that
`DependsOnSessionValues` (over a policed table, or of a unit that binds `session::x`), never cached, a round trip each.

**Feature 050 – SQL Logging** (`specs/050-sql-logging/spec.md`): `LoggerFactory` of the options makes `Goodb.Core` wrap the
data source and its sessions (`Persistence/Logging`); providers know nothing of logging, and values of parameters are private.

**Feature 047 – Map Items** (`specs/047-map-items/spec.md`): `map[key]` reads one optional item (a join for a `Map` of entities),
and `Set<V>(from: Entity, value: member)` is a collection of values that only reads (`ValueStorage` says where values are kept).

**Feature 054 – Bytes** (`specs/054-bytes/spec.md`): `Bytes` is `byte[]` (`bytea`, `BLOB`), compared by content in the database
only, so it identifies nothing (`GoodbType.CanIdentify`); in a collection of a shape SQLite sends it as `hex`, NULL kept apart.

**Feature 059 – Row Locks** (`specs/059-row-locks/spec.md`): `for update` and the other strengths lock the rows of `from`
(or of `of`) on PostgreSQL. The lock is in the block that chooses the page, the session refuses it outside a transaction
(`PreparedStatement.LocksRows`), a SQLite session throws, and only a project of the SQLite provider alone is a build error
(`ORM490`–`494`). `skip` is refused with it, as PostgreSQL locks what `OFFSET` passes over.

**Feature 078 – `??=`** (`specs/078-coalesce-assignment/spec.md`): `a.x ??= v` is read by the parser as `a.x = a.x ?? v`
(`Assignment.IsCoalescing` for the messages); `??` in `@check`/policies is `COALESCE`, refused in a check over `Decimal`/`Float`.

**Line ends (`ORM530`)**: a text of a `.goql`/`.goml` file keeps those of its file; `LineEndWarnings` warns of a CRLF,
outside the models (any diagnostic there leaves a file unread), and `migration create` reads CRLF as LF, as the hash does.

**Feature 052 – Missing Values** (`specs/052-missing-values/spec.md`): `name: Type?` is a parameter that may be missing and
`null` a value where one is assigned; `optional` (a filter left out) is another thing, and a `Type?` parameter is never compared.
A `? :` that is the assigned value takes `null` in a branch (`NullExpression`, `PredicateTranslator.Assigned`).

**Feature 049 – Module References** (`specs/049-module-references/spec.md`): a name is looked for in its module and then in
the project (`module.Name` says which; `SchemaLinker` resolves what one file cannot); `external entity` is never created,
altered or dropped, takes no policy (`ORM433`), and `apply`, `status` and `baseline` check its table (`ORM436`). `adopt` makes nothing: `create`
adds the policy in an `alter` after it, and `PolicyReview` says for the three commands what a table lacks (`ORM554`).

**Feature 043 – Extensions** (`specs/043-extensions/spec.md`): `postgres::extension x @schema("s");` belongs to the database;
migrations activate it, and `apply` looks at all pending ones before the first runs (`ORM252`–`254`, `src/Shared/PostgreSql`).

**Feature 044 – Column Types** (`specs/044-column-types/spec.md`): `@postgres::column_type("…")` gives the column of a `String`
or a `Uuid` another PostgreSQL type; the C# type stays, the SQL casts what meets the column and never the column (`ORM390`–`394`, `ORM255`).

**Feature 045 – C# Types** (`specs/045-csharp-types/spec.md`): `scalar Email extending String @csharp("Domain.Email", converter: "…");`
gives a value a C# type of the user through an `IDatabaseConverter`, and the database keeps the base. Each `SqlInput` says what it is in
C# (`Converted`); what is computed, or is of a wider type than the base, has no type of the user (`ORM395`–`398`).

**Feature 039 – Language Server** (`specs/039-language-server/spec.md`): `goodb-language-server` shows the diagnostics
of the build while `.goql` files and migrations are written, from `ProjectCheck.Run` and `MigrationCheck.Run`; in
`.goql` files it also answers semantic tokens, definition, hover, references and highlights from the `NameIndex` that
`ProjectCheck.Run` fills (names of every file, descriptions of the open ones), document symbols from the document alone,
and completion from what the parsers say they expect at the cursor.
No rule is written in it, and it says no less than the generator in the projects whose settings it reads. The Zed extension
starts it; `tooling/language-server` smokes and measures it.

**Feature 035 – Alias and Trait** (`specs/035-alias-and-trait/spec.md`): `alias Name = Type;` is another name for a type,
resolved over every file of its module before any file is parsed (`SchemaReader.ReadAll` for what reads files itself), and
gone after the parser. `trait Name { … }` is members that entities reuse through `extending`: the same declaration as an
`abstract entity` (`EntityKinds` says where they differ), with no table, type or interface.

**Feature 037 – Value Collections** (`specs/037-value-collections/spec.md`): a `Set`, `List`, `Bag` or `Map` of values is one
column of its owner (a PostgreSQL array or `jsonb`, JSON text on SQLite), not a collection of entities: no key, order or owner.
`ValueCollectionType` says what a type is one, `ValueCollectionJson` is the codec of both providers, each change is one
statement over the stored value, and `Contains`/`ContainsKey` are `@>`/`?`. SQLite uses the `goodb_*` functions of its provider.

**Feature 034 – Collections** (`specs/034-collections/spec.md`): what is about a collection stands in parentheses after its
type (`order:`, `key:`, `owner:`; a name without quotes is a member), and `@order_by`/`@key` are errors (`ORM105`) that
`tooling/convert-annotations` rewrites. A `Set<T>` is an `IReadOnlySet<T>` (`KeyedSet<T>` in the kernel) that compares by the
key of its elements, so a shape of it selects the key; `titles: text` takes one member without a record.
`index: member` (with `start:`) orders a `List` by that member and then by the key, and an `insert` that leaves it out
computes the next position of the owner in its statement; nothing else maintains the positions.

**Feature 026 – Let and Subqueries** (`specs/026-let-and-subqueries/spec.md`): `let name = value`, `[left] join a in Entity on …`
(`a?.member`), queries in parentheses as collections, and aggregates (`Any`, `All`, `Count`, `Sum`, `Average`, `Min`, `Max`).
Every query is a `SelectBlock` over a table or another block; clauses apply in the order they are read.

**Feature 029 – Schema Values** (`specs/029-schema-values/spec.md`): `@generated` keys, `@default` values and counted `@concurrency`
members; `overwrite` assigns a generated key or a version in an `insert`.

**Feature 038 – Annotations After** (`specs/038-annotations-after/spec.md`): a member, a `scalar` and a `module` take
their annotations after their type or name (`id: Uuid @primary;`); `entity` and `trait` keep them in front. Migration
files are `.goml`, in the Goodb Migration Language.

**Feature 028 – Annotations** (`specs/028-annotations/spec.md`): constraints and database names are annotations
(`id: Uuid @primary;`, `@unique(a, b) entity E`, `@table(…)`). The `{ constraint …; }` blocks, `db("…")`
and `annotation` are errors (`ORM105`); `tooling/convert-annotations` rewrites them.

**Feature 027 – Existing Databases** (`specs/027-existing-databases/spec.md`): a schema maps onto the names of a database that
exists, and `migration baseline` records it without running anything.

**Feature 012 – EdgeQL-Style Constraints** gave GoodbQL a uniform **constraint system** modeled on Gel/EdgeDB, with familiar
names (`unique`, `check`, `max_length`, …), written since 028 as annotations (`@unique(a, b)`, `@check(…)`,
`name: "…"` pins the SQL name). It added **custom scalar types** (`scalar Code extending String @max_length(3);`) and
**entity inheritance/composition** (`abstract entity` + `extending`, flattened into one table). Touches
lexer→parser→`SchemaModel`→validator(ORM029+)→`SqlIr`(`ConstraintDef`)→per-dialect DDL renderers (PG full; SQLite `regex`
fallback)→`EntityBindingEmitter`, plus the 011 grammar. The background plans below remain completed-feature context:

**Feature 011 – DQL Syntax Highlighting** turns the GoodbQL DSL into a first-class citizen in editors. It delivers:
- A portable grammar (Tree-sitter primary + TextMate secondary) maintained in `tooling/grammar/`.
- The Zed extension (`tooling/zed-goodbql`), which comes first. The VS Code extension was removed for now; the TextMate
  grammars stay for editors that read them.
- Best-effort repository viewing (GitHub etc.) via `.gitattributes` + planned future Linguist contribution.
- Explicit design for future expansion to JetBrains Rider and other editors.

Key decisions from clarify: web/repository highlighting stays in scope; grammar must be designed for extensibility from day one; the grammar is owned and maintained in our repository rather than depending on external projects. All of this is in service of Principle IV (First-Class Tooling) and Principle I (Developer Experience First). Background completed features remain below.
**Feature 018 – Typed Collections** (`specs/018-typed-collections/spec.md`) replaced the JSON transport of 009's to-many nodes:
PostgreSQL sends one typed array per column (`array_agg` in a lateral subquery), SQLite one JSON array per column; the generated
reader is the same for both, over `IFieldReader.GetCollection`.

**Feature 020 – JsonText** (`specs/020-json-text/spec.md`): `Json` is `jsonb` (compares with `==`/`!=`), `JsonText` is `json` (exact text,
no comparison: ORM041/ORM030).

**Feature 017 – Explicit Transactions**: a session is **stateless**, without an identity map (FR-009).

Feature 009 turns the query `select` into an **EdgeQL-style shape** blended with the
LINQ grammar and **flattens entities** by removing the runtime relationship wrappers
(`Ref`/`RefSet`/…). Shaped reads return nested immutable projections (shape = type);
nested to-one is a join and to-many an aggregated collection (018), in **one round-trip**.
Relationships
become **schema-only metadata** driving joins, navigation (`a.writer.name`), shapes, and
EdgeQL **backlinks**; entities expose the **FK id scalar** (`WriterId`). Also: free
composition `select { x = a.f, y = b.g }`, read-side `with` as **CTEs** (single query),
`into` user records (structural match). `SqlIr` is currently a flat single-table builder
→ joins/subqueries/CTEs/JSON are **net-new IR**. **Breaking (MAJOR)**; Principle III
"links loaded/unloaded" clause to be amended (`/speckit-constitution`). Phased P-A…P-G;
to-many/JSON is the high-risk core. The background plans below remain completed-feature
context:
Feature 008 turns the placeholder `tests/Goodb.Benchmarks` into a real
**BenchmarkDotNet** suite comparing **Goodb vs Dapper, EF Core, Insight.Database**
across five operations (read-by-key, filtered read, insert, update, delete) over one
shared **in-memory SQLite** DB — Goodb owns the DDL (`GoodbSqlite.EnsureCreatedAsync`),
peers bind to the same table; `MemoryDiagnoser` + Goodb baseline; single-command run
(`dotnet run -c Release --project tests/Goodb.Benchmarks`) + CI `Dry`-job smoke. The
project ref swaps PG → `Goodb.Provider.Sqlite`; not AOT (peers use reflection); Insight
via inline-SQL APIs (provider shim as fallback — primary risk). The background plans
below remain completed-feature context:
`specs/005-sqlite-nmemory-providers/plan.md` — Feature 005 generalizes the PostgreSQL-only `SqlRenderer` into a **multi-variant
dialect framework** (per-dialect renderers over the existing neutral `SqlIr`,
rendered at build time) and adds the **SQLite** provider (`Goodb.Provider.Sqlite`,
AOT-clean via `Microsoft.Data.Sqlite.Core` + `bundle_e_sqlite3` + explicit
`Batteries_V2.Init()`). Generated code selects the SQL variant by `session.Dialect`
(`enum DialectId { PostgreSql, Sqlite }`) — a branch over const strings, no runtime
SQL compilation; PG output stays byte-identical. NMemory was considered and is not planned (it has no SQL, and what
imitates PostgreSQL is not PostgreSQL). Cross-provider
parity proven by one parameterized conformance suite (PG via Testcontainers + SQLite
in-memory). The predecessor plans below remain the completed-feature background:
`specs/003-linq-dql-grammar/plan.md` — done + green: the cutover (LINQ grammar) and
`returning` for insert/update/delete. **Remaining (post-2026-05-26 clarify, see
plan.md "Post-clarify design" + FR-020/021/022)**: ref → `<ref>_id` FK column +
`alias.ref = expr` (FR-020); a **`with name = (expr)` block + single terminal
`select`** that binds each expression's result object (ref/FK context → target PK)
and executes each binding as its own SQL statement in the transaction — portable,
**not** CTE-bound (FR-021/022); this supersedes the old "multi-command" framing.
Sibling `specs/004-raw-string-sql/plan.md` (done): generated SQL emitted as C#
multi-line **raw string literals** (`"""…"""`) — value byte-identical. 003 is a **front-end
grammar replacement** built on `specs/002-immutable-command-dml/` (the immutable,
command-driven direction — its runtime semantics are preserved unchanged): the DQL
unit surface becomes a **LINQ-/SQL-hybrid, brace-delimited grammar** with explicit
aliases and C#/TypeScript operators. Units are `query name(...) { from u in E where
u.x == p select u }` (reads) and `mutation name(...) { insert|update|delete E u …
[returning …] }` (writes); unit names are snake_case → PascalCase C# methods;
entities PascalCase; value types **PascalCase** (Feature 012): `String Char Byte Short Int Long
Float Double Decimal Bool Uuid DateTime LocalDateTime Date Time Bytes Json JsonText` (+ `optional T`); old lowercase aliases
removed (ORM003). Operators: `== != < <= > >= && || !`,
assignment `=`; members alias-qualified (`u.email`). Mutation result is inferred
(insert→id, update/delete→affected count) and optionally shaped by `returning`
(mirrors `select`) or a trailing read; multi-command blocks flow values via `with`.
Removed 002 forms (`command`, `= …;`, leading-dot, `:=`, `and`/`or`) MUST NOT parse.
Only the generator front end (lexer/parsers/models/naming + the two emitters'
mapping) changes; the SQL IR/renderer, immutable entities, session, and provider
are reused from 002. `specs/001-orm-aot-sourcegen/` remains the deeper return point.

Key conventions: .NET 10 / C# 14; AOT-first (zero library trimming/AOT warnings,
no runtime reflection or query compilation on hot paths, no boxing); build-time SQL
via a Roslyn incremental source generator; ValueTask-first async (await-once
discipline) + IAsyncEnumerable streaming; feature-first layout with dependencies
pointing one direction inward (Goodb.Abstractions = stable kernel, Goodb.Core =
engine, adapters = Provider.PostgreSql / Spatial.PostgreSql / Tool). Use semantic
folder/namespace names, NOT architectural labels: there is no `Ports` namespace —
abstraction interfaces are grouped by capability (Abstractions.Providers, .Mapping,
.Migrations, .Native; plus .Sessions, .Links, .Querying).

Testing: TUnit (source-generated, AOT-native; runs on Microsoft.Testing.Platform,
so test projects are `Exe` and `dotnet test` works). Use TUnit's built-in
assertions (Shouldly only if they prove insufficient). Provider/connectivity and
provider-specific behavior are verified against a REAL provider in ephemeral Docker
via Testcontainers — never mocks; a Docker daemon is required. Generator tests use
Verify (`Verify.TUnit` + `Verify.SourceGenerators`) snapshots + cacheability checks.

GoodbQL conventions: a module maps to a DB schema (schema-qualified DDL/SQL).
Generated namespace = PascalCaseEachPart(project RootNamespace + schema-file folders
+ module) — e.g. schema/app.goql in Goodb.Sample.Quickstart → namespace
Goodb.Sample.Quickstart.Schema.App (NOT the bare module). Member syntax is
`name: TypeExpr[?]`: value type ⇒ property; single ref `name: Target`; collections
`Set<T>`/`List<T>`/`Bag<T>`/`Map<K,V>`. Relationship types (kernel): `Ref<T>`,
`RefSet<T>`, `RefList<T>`, `RefBag<T>`, `RefMap<K,V>` (renamed from Link/LinkSet) —
each a readonly struct with an Unloaded sentinel. Single-ref optionality is the
nullability of the type arg (orthogonal to load-state): required `owner: User` →
`Ref<User>`; optional `manager: User?` → `Ref<User?>` (so `Ref<T> where T : class?`);
collections take no element `?` (`Set<User>` → `RefSet<User>`). Properties + single
refs are required by default (`?` optional → C# `required`); collections default to the
Unloaded sentinel (`= RefSet<T>.Unloaded`), NEVER `= []`. Non-nullable members emit
C# `required`; materialize via a generated [SetsRequiredMembers] ctor on the entity
partial (ordinary setters; public parameterless ctor kept for required-init) — NOT
UnsafeAccessor/backing-field (fragile). Reads via public getters. Entities get
PK identity Equals/GetHashCode by default (opt out `[NoIdentityEquality]`).
Projections may target user-owned plain records (no Goodb types) — the Clean-Arch
boundary. (The committed kernel/generator predate the Ref rename + collections +
equality — revision pending; see plan.md Phase notes.)
<!-- SPECKIT END -->

## Commands
- Build: `dotnet build Goodb.slnx`
- Test: `dotnet test Goodb.slnx`
- Lint: `dotnet format Goodb.slnx --verify-no-changes`
- CI: GitHub Actions (`.github/workflows/ci.yml`)
- `llms.txt` is what an agent of another project reads: change it with the language. `ExampleCompilationTests` compiles its GoodbQL examples; the C# one and the table of mistakes are checked by hand.
