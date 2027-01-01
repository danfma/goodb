# Feature Specification: Session Values Over A Connection Of The Application

**Feature Branch**: `067-connection-values`

**Created**: 2026-12-27

**Status**: Draft

## Context

A session over a connection of the application ([051](../051-existing-connection/spec.md)) holds no session values
([041](../041-policies/spec.md)), so it refuses every table with a policy. A database that already isolates its tenants by
row level security, and whose application already sets those values itself, can therefore not start to use Goodb beside its
present data access.

```csharp
await using var transaction = await connection.BeginTransactionAsync();
// The application sets its own values, as it always did.
await SetTenantAsync(connection, transaction, tenant); // set_config('school.tenant_id', …, true)

await using var session = GoodbPostgres.CreateSession(
    connection, transaction, new SchoolSessionValues { TenantId = tenant });

var students = session.ListStudents();
```

The session is given the values that the application says it has set. Goodb **writes none of them**: it reads them and
compares.

## Requirements

### Creating the session

- **FR-001** `GoodbPostgres.CreateSession` and `GoodbSqlite.CreateSession` take, after the connection and the transaction,
  the values, as `OpenSessionAsync` does: one `ISessionValues` or an `IReadOnlyList<ISessionValues>`, each also with the
  options of the provider. They are refused as `OpenSessionAsync` refuses them (two records of one module, two records
  that give one setting two values, a value that the database would read as none), and `ISession.SessionValues<T>()` gives
  the records back in the same way.
- **FR-002** Values need a transaction: a `null` transaction is an `ArgumentException` that says why, on both providers.
  An empty list is no values, and the session is one of 051.
- **FR-003** A session without values is as before: FR-015 of 051 holds, with the roles of 065.
- **FR-004** The overloads that take only options are preferred by overload resolution, so that `null` and `new()` as the
  third argument still mean the options.

### What is compared, and when (PostgreSQL)

- **FR-005** A statement **depends on the values** when it reads or writes a table with a policy, or belongs to a unit that
  reads `session::x` (a `@default(session::x)` that an insert takes included). Every statement of such a unit depends, so
  that a unit of several statements is refused before its first one.
- **FR-006** Before **each** such statement, Goodb reads `current_setting(name, true)` of **every** value of the session and
  compares it, ordinally, with the text that `SessionSetting` writes for the value given. Nothing is cached: the application
  may change a setting, or roll back a savepoint that restores the former one, between two calls. Statements that go in
  one batch ([053](../053-batched-commands/spec.md)) are one call: the values are compared once, before the first of them,
  when any depends on them, and none runs when they are refused.
- **FR-007** A setting that is missing, empty or different is an `InvalidOperationException` before the statement runs. The
  message names the setting and says whether it is missing or different. It **never holds either value**. The transaction of
  the application stays usable.
- **FR-008** Goodb never calls `set_config` on such a session, and leaves every setting as the application had it, after a
  failed call too.
- **FR-009** The comparison costs **no round trip** (#433; it was one for each statement or batch that depends on the values).
  It goes in the batch of the statement, in front of it, as does the question of FR-012: a condition that does not hold fails
  a cast, whose text is a marker with a position and no value, and the server runs nothing after it. A savepoint stands around
  the questions, and is **released before the statement**. Around the statement too, each that writes would take a
  subtransaction id of the transaction of the application, of which PostgreSQL slows down past 64; that is why it was not
  done before. After a refusal the savepoint is rolled back to and the whole question is asked again, alone, for the message. If that
  answer is yes, as when another connection repaired the policy between the two, the call is refused all the same, with a
  text that says so.
- **FR-010** A value set for the session (`set_config(…, false)`, `SET`) is what `current_setting` gives, and what a policy
  reads: it is accepted when it is equal. Goodb does not ask how it was set.
- **FR-011** SQL that a program sends itself through the session carries no mark, and is not compared. A statement that touches
  no policed table and belongs to a unit that reads no session value is not compared either.
  **What the database reaches by itself is not seen**: a `function` that a unit calls, a view mapped as an entity without a
  policy, or a trigger may read a policed table, or a setting, and Goodb does not compare for it. Its policies
  then apply to what the application set, which may be another tenant than the one the session was given. A session of
  `OpenSessionAsync(values)` differs here: it sends its values with every statement. A referential action of a foreign
  key, as `ON DELETE CASCADE`, is held by no policy at all, on any session.

### The form of the values

Texts are compared as they are. A value that the application set in another form is refused.

| Type | Form | Example |
| --- | --- | --- |
| `String` | as it is | `acme` |
| `Char` | the character | `a` |
| `Bool` | `true` or `false` | `true` |
| `Byte` `Short` `Int` `Long` | invariant, no separators | `-42` |
| `Float` `Double` | .NET round-trip (`R`), invariant | `1.5`, `1E+20` |
| `Decimal` | invariant, **with the scale of the value given** | `1.50` |
| `Uuid` | lower case, with hyphens | `0199c1a0-1111-7000-8000-000000000abc` |
| `Date` | `yyyy-MM-dd` | `2026-12-27` |
| `Time` | `HH:mm:ss.ffffff` | `08:05:00.000000` |
| `DateTime` | UTC, `yyyy-MM-ddTHH:mm:ss.ffffffZ` | `2026-12-27T08:05:00.000000Z` |
| `LocalDateTime` | `yyyy-MM-ddTHH:mm:ss.ffffff` | `2026-12-27T08:05:00.000000` |

A `scalar` or `alias` has the form of its type. A scalar with `@csharp` (045) has the form of what its converter gives the
database.

### The rest of a session

- **FR-012** The check that the role is one that policies hold is that of any session, with
  `DangerouslyAllowRoleThatBypassesPolicies`. It is asked once for each table of the **session**, in the batch of the first statement that needs it, as a session over a
  connection has no data source: a `SET ROLE` after that is not seen by it. It asks for the policy of the schema by name and
  comment, so a database whose policies were written by hand has to be given those of Goodb; this feature changes nothing
  of that.
- **FR-013** The roles of 065 and `session::` work as on any session: a module of which the session holds no values is left to
  the role, or refused. The values that the session does hold are compared before every statement that depends on them.
- **FR-014** Savepoints, `with` blocks, row locks and every refusal of 051 are unchanged. A refusal of a comparison inside a
  unit leaves the unit to be rolled back as any failure does.

### SQLite

- **FR-015** SQLite has no settings and isolates nothing, and nothing is compared. A unit that reads `session::x` binds the
  value of the record that the session holds, as on a session of `OpenSessionAsync(values)`. `@policy` is refused, and
  `@postgres::policy` runs without isolation, as there.

### Logging

- **FR-016** The values are parameters of the comparison, so a server that logs the parameters of its statements
  (`log_statement`, `log_min_duration_statement`) logs them with it, as with the `set_config` of the application. A refusal is also an error of the server, which logs the
  parameters of that comparison where `log_parameter_max_length_on_error` asks for it. Before #433 the names alone were sent. The comparison is made inside the provider, as the check of the policies is, and so is not logged (050). No value of
  a setting is in a message of Goodb, so none reaches a log through a refusal. A parameter that binds `session::x` is logged as
  any parameter is, only with `LogParameterValues`.

## Public surface

- `GoodbPostgres.CreateSession` and `GoodbSqlite.CreateSession`: four overloads each.
- `ConfiguredSession.Over(Func<IReadOnlyList<SessionSetting>, IDbSession>, ISqlDialect, GoodbOptions, IReadOnlyList<ISessionValues>)`,
  for who writes a provider.
- `PreparedStatement.UnitReadsSessionValues`, which the generator sets, and `AdmittedStatement.DependsOnSessionValues`,
  which says for every provider before what to compare.
- `ConfiguredSession.Over(IDbSession, …)` of 051 is gone: no provider used it.

## Out Of Scope

- Writing the values on the connection, in any form.
- Looser comparison of forms (a `Uuid` in upper case, a `Decimal` with another scale).

## Success Criteria

- A statement of Goodb that depends on the values (FR-005) never runs over those of another tenant than the one the session
  was given: proven on PostgreSQL with each way of the setting being absent or other.
- A session without values, and one of a factory, behave and cost as before.
- The AOT smoke test publishes with no warning.
