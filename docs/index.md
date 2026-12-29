# Goodb Documentation

This documentation is for developers evaluating, trying, or contributing to Goodb. It is plain Markdown, so it reads in the repository and on GitHub as it is; the [README](../README.md#documentation-site) says how to build it as a site, in English and Brazilian Portuguese.

## Reading Paths

New to the project:

- Start with the [README](../README.md).
- Check the [capability status](status.md).
- Follow [getting started](getting-started.md).

Trying Goodb in code:

- Read [getting started](getting-started.md).
- Learn the [GoodbQL schema language](guides/goodbql-schema.md).
- Learn [queries and mutations](guides/queries-and-mutations.md).
- Group writes with [sessions and transactions](guides/sessions-and-transactions.md).
- Keep tenants apart with [session values and policies](guides/multi-tenancy.md).
- Check [naming and generated code](guides/naming-and-generated-code.md).
- Look up compiler and migration [diagnostics](diagnostics/index.md).
- [Test against a real PostgreSQL](guides/testing.md), one database for each test.
- Change a database with [migrations](guides/migrations.md).
- Map a schema onto an [existing database](guides/existing-databases.md).
- See the diagnostics while you write, with the [language server in Zed](guides/language-server-zed.md).

Working with a coding agent in a project that uses Goodb:

- Give it [llms.txt](../llms.txt): the language and the mistakes to avoid in one file, with links to the rest.

Reviewing or contributing:

- Read [architecture](architecture.md).
- Read [design decisions](design-decisions.md).
- Use [SpecKit sources](speckit-sources.md) to trace claims back to the design artifacts.

## Documentation Set

- [Getting started](getting-started.md)
- [Capability status](status.md)
- [GoodbQL schema guide](guides/goodbql-schema.md)
- [Queries and mutations guide](guides/queries-and-mutations.md)
- [Sessions and transactions](guides/sessions-and-transactions.md)
- [Multi-tenancy](guides/multi-tenancy.md)
- [Testing](guides/testing.md)
- [Naming and generated code](guides/naming-and-generated-code.md)
- [Diagnostics](diagnostics/index.md)
- [Language server in Zed](guides/language-server-zed.md)
- [Migrations](guides/migrations.md)
- [Existing databases](guides/existing-databases.md)
- [Architecture](architecture.md)
- [Design decisions](design-decisions.md)
- [SpecKit sources](speckit-sources.md)
