# Feature Specification: Logging The SQL

**Feature Branch**: `050-sql-logging`

**Created**: 2026-12-26

**Status**: Draft

## Context

An application cannot see the statements that Goodb sends without turning on the log of the driver, which PostgreSQL has and
SQLite does not. An application now gives a `Microsoft.Extensions.Logging.ILoggerFactory` to the session factory, and every
statement that goes through the port of the driver is logged, the same way on both providers.

```csharp
await using var factory = GoodbPostgres.CreateSessionFactory(
    connectionString,
    new PostgreSqlOptions { LoggerFactory = loggerFactory, LogParameterValues = false }
);
```

## Requirements

### Options

- **FR-001** `GoodbOptions` (abstract, in `Goodb.Core`, `Goodb.Core.Persistence`) has `LoggerFactory` (default none) and
  `LogParameterValues` (default false). Later features add their options to this type. Each provider derives its own
  from it, so that one is never given the options of another: `PostgreSqlOptions` has those of the policies
  ([041](../041-policies/spec.md)), `SqliteOptions` has `ConfigureConnection`. The name has the product in
  it because `SessionOptions` is also a type of ASP.NET Core, which web projects import by themselves.
- **FR-002** Every way to create a factory or a data source takes the options: PostgreSQL from a connection string and from an
  `NpgsqlDataSource`; SQLite from a connection string.
- **FR-003** `IDataSource` and `IDbSession` are wrapped in `Goodb.Core`. Without a `LoggerFactory` there is no wrapper.
  Neither provider session knows about logging. Only `Microsoft.Extensions.Logging.Abstractions` is referenced, by
  `Goodb.Core`.

### What is logged

- **FR-004** The category is `Goodb.Sql`. Event ids and names are public constants (`SqlLogEvents`).
- **FR-005** A statement that ended is one `Debug` entry with the SQL, the duration and the rows affected or read. One that
  failed is one `Error` entry with the exception, the SQL and the duration. One that the caller cancelled is `Debug`.
- **FR-006** A read is a stream: its duration goes from the call to the end of the enumeration or its disposal. An enumeration
  stopped early has an event of its own, with the rows read until then. A query that is never enumerated sends nothing and logs
  nothing. One statement has one entry, never two.
- **FR-007** The connection of a session that does not open, or that the application fails to configure, is `Error`, or `Debug` when the caller cancelled it; one that opens has no entry.
  Begin, commit and rollback are `Debug`, and so is the schema lock. One that fails is `Error`.
- **FR-008** The wrapper changes nothing of the semantics of `IDbSession`: two calls at once, disposing while a call runs and a
  commit given up behave as without it. The values of a session and the tables whose policy is checked (041) go through, and are
  not logged. The ports `IDataSource`, `IDbSession` and `IParameterWriter` have no member with a default, so that a wrapper
  cannot leave one out; nor do `ISession` and `ISessionFactory`, but for the overload that opens a session with one record of
  values, which calls the one for several.

### Values of parameters

- **FR-009** Off by default: an entry names the positions of the parameters and no value. `LogParameterValues = true` writes
  the values. Text longer than 200 characters is cut and its length said. Binary is hexadecimal, JSON is text, arrays and maps
  are written by their items, under the same limit.
- **FR-010** What is bound does not change, and nothing is boxed for the log when values are off.
- **FR-011** The exception of a driver is logged as the driver gives it. The guide says what Npgsql puts in it.

### Schema creation

- **FR-012** `EnsureCreatedAsync` over a data source that was created with the options is logged. `EnsureCreatedAsync` over a
  connection string is not.

## Out Of Scope

- What a provider sends below the port, such as `PRAGMA`s, the `BEGIN` and `COMMIT` that SQLite makes around a write outside a
  transaction, or the queries of Npgsql about types.
- The log of the `goodb` tool and of `Goodb.Migrations`.
- Metrics and traces.

## Success Criteria

- A read by key without options costs what it costs on `main`. The cost with a logger whose level is off is measured and
  written down.
- The AOT smoke test publishes with a logger in use, with no warning.
