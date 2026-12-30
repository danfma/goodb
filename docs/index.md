# Goodb Documentation

This documentation has two parts:

- **Use Goodb** — for developers building applications with Goodb: [getting started](getting-started.md), guides, reference, diagnostics, and benchmark summary.
- **Contribute** — for contributors working on Goodb itself: [building and testing the repository](contributing/index.md), architecture, design decisions, SpecKit sources, and raw benchmark tables.

## Reading Paths

Starting out:

- Follow [getting started](getting-started.md) from an empty folder to a first query.
- Check the [capability status](status.md).
- Compare performance in the [benchmarks summary](benchmarks/index.md).

Using Goodb in an application:

- Learn [schema basics](guides/schema-basics.md), [types, constraints, and indexes](guides/types-and-constraints.md), and [references and collections](guides/references-and-collections.md).
- Learn [queries](guides/queries.md), [shapes, joins, and subqueries](guides/shapes-joins-and-subqueries.md), and [mutations](guides/mutations.md).
- Group writes with [sessions and transactions](guides/sessions-and-transactions.md).
- Keep tenants apart with [session values and policies](guides/multi-tenancy.md).
- Change a database with [migrations](guides/migrations.md).
- [Test against a real PostgreSQL](guides/testing.md), one database for each test.
- Go further with [custom types and database features](guides/custom-types-and-database-features.md) and [groups, collections, functions, and raw SQL](guides/advanced-units.md).
- Map a schema onto an [existing database](guides/existing-databases.md).
- See diagnostics while you write, with the [language server in Zed](guides/language-server-zed.md).

Reference:

- Check [naming and generated code](guides/naming-and-generated-code.md).
- Look up compiler and migration [diagnostics](diagnostics/index.md).
- Give a coding agent [llms.txt](../llms.txt): the language and the mistakes to avoid in one file, with links to the rest.

Contributing to Goodb:

- Start at [Contribute](contributing/index.md).
