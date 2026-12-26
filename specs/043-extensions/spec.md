# Feature 043: Extensions of PostgreSQL

A schema declares the extensions that its database needs. Migrations activate them, and `apply` refuses before it
changes anything when it cannot.

```
module app;

postgres::extension unaccent @schema("public");
postgres::extension "uuid-ossp";

function unaccent(value: String): String = "public.unaccent";
```

## Declaration

```
extension := 'postgres' '::' 'extension' (identifier | string) annotation* ';'
```

- **FR-001**: An extension is declared at the level of a module, in any file of it. It belongs to the database, not to
  the module: the `@schema` of the module says nothing of it.
- **FR-002**: The name is quoted where it is no identifier. `@schema("…")` is the database schema of the objects of the
  extension; without it, `public`. No other annotation is taken.
- **FR-003**: The name and the schema are identifiers, always quoted, never SQL. An empty one, one with a control
  character or a separator of lines, or one longer than 63 bytes in UTF-8 is `ORM386`. The case is kept.
- **FR-004**: `extension` without `postgres::`, or with `sqlite::`, is `ORM385`, which says what to write. A word that is
  no database is `ORM380`. `extension` is not a reserved word.
- **FR-005**: One extension declared more than once with one schema is one. With two schemas it is `ORM387`, which names
  both places.
- **FR-006**: No version is declared, nothing is `CASCADE`, and types of extensions in columns are not part of this.

The snapshot (`SchemaSnapshot.Extensions`) carries them.

## Migrations

```
create postgres::extension unaccent @schema("public");
alter postgres::extension unaccent @schema("ext");
keep postgres::extension unaccent;          // drop postgres::extension unaccent;
restore postgres::extension unaccent;
drop postgres::extension unaccent;
```

- **FR-010**: `create` writes the statements of extensions before those of modules and tables, those of new extensions in
  the order of their declarations (the files by path), so that one that another requires can be declared first.
- **FR-011**: An extension that leaves the schema is not dropped: `create` writes `keep` with the `drop` beside it as a
  comment, as for a table, and `status` lists it as kept. One that comes back is restored.
- **FR-012**: A changed `@schema` is `alter`, which runs `ALTER EXTENSION … SET SCHEMA`.
- **FR-013**: `drop` deletes: it needs `--allow-destructive`. It runs without `CASCADE`.
- **FR-014**: The statements stand outside of `declare`. They name no module, and `module x;` does not apply to them.
- **FR-015**: SQLite passes over them in silence.

## Running

A `create` on PostgreSQL is one `DO` block: nothing when the extension is active in the schema; an error when it is
active in another one; else the schema when it is missing, and the extension, in the transaction of the migration. An
`alter` creates a missing one and moves one that is elsewhere. `script` writes the same blocks. `baseline` and `mark` run
nothing.

- **FR-020**: `apply` looks at every extension of the pending migrations, in their order, before it runs the first:

| Found | Then |
|---|---|
| not active, may be created | the migration creates it |
| active in the schema declared | nothing to do, with no right to create extensions |
| active in another schema | `ORM252`: where it is, and `@schema` or `ALTER EXTENSION … SET SCHEMA` |
| to be moved, and it cannot be moved | `ORM252` |
| no right to create, move or drop it | `ORM253`: the command for an administrator, and to run `apply` again |
| not on the server, or one that it requires is neither active nor created before it | `ORM254` |

  An activation that finds the extension in a schema where a later pending statement moves it needs nothing, and so
  does a move that the role may not make. It is how such a role gets past `create` and `alter` that are both pending: an
  administrator creates the extension in the last schema, which is the command the refusal shows. A role that may move it
  makes every move.

  The check looks at the statements of extensions alone. What a pending `sql` block creates by hand is not foreseen: a
  declared extension that requires it is refused (`ORM254`) until it is active, or declared itself.
- **FR-021**: What the catalogue does not foretell, the error of the database says: `42501` of such a statement is
  `ORM253`, and `0A000` of one whose extension is not on the server is `ORM254`.
- **FR-022**: `GoodbPostgres.EnsureCreatedAsync` activates the declared extensions before the tables, with the same
  refusals (`InvalidOperationException`), in the order in which the program registers them (that of
  their declarations), each after those that it requires.
- **FR-023**: The schema that an extension is declared in, or that a later migration takes it to, may hold it. So
  `rename module` moves its tables one by one instead of that schema, and `drop module` leaves the schema there.

## Functions that the database does not have

- **FR-030**: `status` with a database and a project says which declared functions ([042](../042-functions/spec.md)) the
  database of PostgreSQL does not have, by name and types of the parameters: it asks the database to resolve a call with
  those types (`PREPARE`), which runs nothing. `status --check` fails for them.
- **FR-031**: `apply` with `--project` (or another option of the project) ends by saying the same as a warning. Without it
  `apply` works from the migrations alone, as before, also in the folder of a project: a deployment builds nothing. A
  project that cannot be built or read is a warning and changes no exit code. An `apply` that is refused looks for none.

## Diagnostics

| Code | Reports |
|---|---|
| `ORM385` | An extension without `postgres::` |
| `ORM386` | A declaration of an extension that cannot be read or used |
| `ORM387` | One extension with two schemas |
| `ORM252` | An extension that is, or has to stay, in another schema |
| `ORM253` | No right over an extension |
| `ORM254` | An extension that the server does not have |
