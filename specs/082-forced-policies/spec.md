# Feature 082: a policy that holds the owner of the table too

PostgreSQL does not hold the owner of a table to its row-level security policies unless the table has
`FORCE ROW LEVEL SECURITY`. Goodb writes `ENABLE` without `FORCE` so that the owner, who runs the migrations, sees every
row; a session of Goodb refuses such a role at the first use of the table.

Where the application connects as the owner of its tables (a non-superuser role without `BYPASSRLS`), or where defense
in depth requires the owner to be held by the policy too, `force: true` adds `FORCE ROW LEVEL SECURITY`:

```goql
session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id, force: true)
entity Venue {
    id: Uuid @primary;
    tenant_id: Uuid @default(session::tenant_id);
    name: String;
}
```

Without `force: true`, every statement, generated file and migration script stays byte for byte as it is.

## The language

- `force: true` is a named argument of `@postgres::policy` without `to:`. It belongs to the table: the policy for every
  role says it.
- `force:` takes the literal `true` alone. Any other value (including `false`, a string, a number or a list) is refused
  with `ORM583`.
- `@policy` (every database) does not take `force:` (`ORM583`).
- `force:` with `to:` is refused (`ORM583`): a `to:` policy only covers its named roles, never every role.
- `for:` requires `to:` (`ORM535`), so `force: true` never stands on a single-command policy. An entity may declare a
  forced general policy (which covers every command) alongside `to:` policies with `for:`: the owner with session values
  keeps all four commands through the general policy, and a session without values passes only for the commands of a
  `to:` role that the owner has the privileges of.
- `force: true` is inherited from an `abstract entity` or a `trait`, and by the table of a collection (`table:` of 048),
  just as the policy itself is. A child entity cannot take it off: omitting `force:` on another general policy leaves
  the inherited `force: true` in effect, and `force: false` is refused (`ORM583`).
- `external entity` takes no policy (`ORM433`).
- SQLite ignores `force: true`, as with every `@postgres::policy`.

## Runtime

- `EnsureCreatedAsync` and migrations emit `ALTER TABLE … FORCE ROW LEVEL SECURITY` together with
  `ENABLE ROW LEVEL SECURITY`.
- For a non-superuser role without `BYPASSRLS` that owns a forced table, PostgreSQL reports
  `row_security_active(c.oid) = true`, so Goodb's session accepts the owner without
  `DangerouslyAllowRoleThatBypassesPolicies` and PostgreSQL restricts its reads and writes to the policy.
- A superuser and a role with `BYPASSRLS` are still never held by `FORCE` and are still refused.
- Foreign keys and unique constraints are checked by PostgreSQL without RLS, so they still see every row across tenants.

## Schema and migrations

### `create` and `alter`

- A new entity with `force: true` is written with `force: true` in `create`.
- An existing entity that gains `force: true` narrows who sees rows: `create` writes an active `alter entity` that
  replaces the unforced policy with the forced one (`remove` + `add`). Applying it does not require
  `--allow-destructive`.
- An existing entity that loses `force: true` widens who reads rows: `create` writes the replacement as comments for a
  person to decide, and running it requires `--allow-destructive`, as removing a policy does.
- Neither gaining nor losing `force: true` drops or recreates the policy when the policy itself did not change:
  gaining it emits `ALTER TABLE … FORCE ROW LEVEL SECURITY`, and losing it emits
  `ALTER TABLE … NO FORCE ROW LEVEL SECURITY`.
- Dropping the last policy of a forced table emits `ALTER TABLE … NO FORCE ROW LEVEL SECURITY` so a future `ENABLE` does
  not inherit a stale `FORCE`.
- Collection tables of an entity gain and lose `FORCE` together with their owner.
- An `adopt`ed entity follows its policy: `create` writes `add @postgres::policy(…, force: true);` in an `alter entity`,
  and an `adopt` that states the forced policy in front puts `FORCE ROW LEVEL SECURITY` in the commented statements of
  `goodb migration script`.

### `status`, `apply` and `baseline`

- For every policed table, PostgreSQL is asked for `pg_class.relforcerowsecurity`.
- Where the schema declares `force: true` and `relforcerowsecurity` is false (for example after a manual
  `ALTER TABLE … NO FORCE ROW LEVEL SECURITY`, or on a baselined or adopted table that was not forced), it is reported
  in the policy review: `status` reports `Diverged` with `ORM554` and exits with 1 (as does `status --strict`), and
  `apply` and `baseline` report it in their notes.
- Where the schema does not declare `force: true` and the database has `relforcerowsecurity = true`, migrations neither
  touch nor remove `FORCE`, and the review reports it as a warning remark (`status` remains `UpToDate`).

### Migrations over forced tables

With `FORCE`, the non-superuser table owner that runs migrations is also held by the policy. Without protection, a
backfill or data statement in a `.goml` file would silently read or change zero rows.

- Any migration on PostgreSQL that has a `.goml` data statement (`update`, `insert`, `delete`), a column fill
  (`FillColumn`, `RequireColumn` with a fill value), or an `sql` block for PostgreSQL runs with
  `SET LOCAL row_security = off` inside its transaction — or `SET row_security = off` for a `without transaction`
  migration, reset afterwards by `RESET ALL` — in both `apply` and `script`, and re-applied after any `sql` block,
  whether or not the schema declares any table `force: true`. A migration of DDL alone keeps its text. An owner of
  tables without `FORCE` sees no difference.
- With `row_security = off`, PostgreSQL fails loudly (SQLSTATE `42501`) on any `sql` block that queries or writes a
  forced table — and on any data statement or fill that reaches a table whose `FORCE` is not declared in the schema
  (for example set by hand, or on a table that became `external`) — instead of silently filtering rows. DDL that does
  not go through RLS (such as `CREATE INDEX CONCURRENTLY` in a `without transaction` migration) still succeeds.
- Goodb's own row-reading or row-writing statements in a migration — column fills (`FillColumn`, `RequireColumn` with
  a fill value), foreign key additions (`AddForeignKey`, whose PostgreSQL validation scan reads both tables), and
  `.goml` data statements (`update`, `insert`, `delete`) — wrap every declared forced table they read or write in a
  conditional lift and restore inside the migration's transaction (both in `apply` and in `script`): `NO FORCE` runs
  only when `pg_class.relforcerowsecurity` is true at execution time and the current role has neither `SUPERUSER` nor
  `BYPASSRLS`, and `FORCE` is restored only for the tables that were lifted. A database whose table did not have
  `FORCE` (after `baseline`/`adopt`, or turned off by hand) stays without `FORCE`, a non-owner role migrating with
  `BYPASSRLS` and grants does not fail with "must be owner", and when `FORCE` is lifted the `ALTER TABLE` holds
  `ACCESS EXCLUSIVE` lock until commit or rollback so no other session observes `NO FORCE` and a failure rolls back
  with the table still forced.

## Tooling and documentation

- Completion offers `force:` on `@postgres::policy` when `to:` is not written, and offers `true` after `force:`.
- The Tree-sitter grammars (`goodbql-tree-sitter`, `goml-tree-sitter`) accept boolean literals as named annotation
  arguments.
- `docs/guides/multi-tenancy.md`, `docs/guides/migrations.md`, `llms.txt`, `tooling/RELEASES.md`, and `CLAUDE.md`
  document `force: true`.

## Diagnostics

| Code | Severity | What |
| --- | --- | --- |
| ORM583 | error | invalid `force:` on a policy (not `true`, on `@policy`, or with `to:`) |
| ORM554 | error | existing diagnostic — also reports a forced table whose `relforcerowsecurity` is false |
