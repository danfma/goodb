# Feature 049 – References Across Files And Modules, And External Entities

## What

A name of a type or of an entity is looked for in its module, over all the files of the module, and then in the whole
project. No file is ever named. Where the name alone does not say which, `module.Name` does. An `external entity` maps
a table that this project does not own.

```goql
module academic;

entity Menu {
  id: Uuid @primary;
  class_group: ClassGroup;        // an entity of another file, found by its name
  operator: platform.Operator;    // the module is written only where it says more
}
```

```goql
module platform;

@table("operators")
external entity Operator {
  id: Uuid @primary;
  name: String;
}
```

## The Rule Of A Name

1. A declaration of the module of the file, in any of its files.
2. Otherwise the only declaration of that name in the project.
3. More than one outside of the module: `ORM043`, which says to write `module.Name`.
4. `module.Name` means that declaration of that module, and nothing else.

### What Reached What

| Where a name stands | Before 049 | With 049 |
| --- | --- | --- |
| Type of a reference | its own file (`ORM002`) | module, then project |
| Element of a `Set`, `List`, `Bag`, `Map` | its own file | module, then project |
| `key:`, `order:`, `owner:`, `index:` | members of the element | unchanged: members of the element, wherever it is declared |
| `extending` | its own file, declared before | own file as before (declared before), else module, then project |
| `scalar` as the type of a member | its own file, declared before | own file, else module, then project |
| `trait` | its own file | as `extending` |
| `alias` | its module | module, then project |
| Entity of a unit (`from`, `join`, `insert`, `update`, `delete`) | module, then project | unchanged |
| Entity type of a parameter | module, then project | unchanged; of several modules it is `ORM043`, as in a `from`, and one whose key has one member is `ORM553` |
| Function call | module; `module::name` for another | module; `module.name` for another |
| Reference in a `.goml` file | its module | its module; `module.Name` for another |

`module.Name` is read wherever the name of an entity, an abstract entity, a trait, a scalar or an alias of a type stands:
in the type of a member, the element and the key of a collection, `extending`, `alias Name = module.Type;`, the type of a
parameter, `from x in module.Entity`, `join`, `insert module.Entity x`, `update` and `delete`.

A function has no lookup over the project: a function of another module is always written `module.name(…)`.
`module::name(…)` is `ORM105`, which writes the new form. `::` stays for what is not of the schema: `postgres::`,
`sqlite::`, `std::now()` and `session::name`.

### Aliases Of A Unit

In `from x in c.orders`, `c` is the alias of a row in scope before it is the name of a module. A unit that has an alias
with the name of a module and also writes that name as a module (`platform.Operator`, `platform.slug(…)`) is `ORM434`:
rename the alias.

### Ambiguity That 049 Brings

- Two files may still each declare an abstract entity, a trait or a scalar of one name. A file that declares it means its
  own. A file that does not, and finds declarations that are written differently, cannot tell which: `ORM043`.
- An abstract entity or a trait that leads back to itself through files is `ORM435`.

## What Crosses

References to one, their collections on the other side, composite keys and shared parts, `with`, shapes, `into`,
`order by` through a reference, and modules that refer to each other. The generated C# names the type of the other
namespace. A foreign key goes between schemas on PostgreSQL; on SQLite the tables are `"module.table"`. The order of
creation does not matter: on PostgreSQL the foreign keys are added after every table, and SQLite declares them with the
table and checks them when a row is written.

## `external entity`

`external` stands before `entity`, after the annotations, as `abstract` does.

- It is mapped, queried and written as any entity.
- It is never created, altered or dropped: not by `EnsureCreated`, not by a migration. No database schema is created for
  it.
- Only the members that are needed are declared. An `insert` that leaves out a required column of the table is for the
  database to refuse.
- A reference to it makes a foreign key, as to any other entity. A collection of it needs its own reference declared.
- Its constraints are declarations for the compiler (a `@unique` for a conflict target, a shared part); the database is
  not asked for them.
- Two projects over one database are the case: the owner declares `entity`, the others `external entity`.

| Case | Decision |
| --- | --- |
| `external` before `abstract entity` or `trait`, or without `entity` | `ORM430` |
| `extending` an external entity | `ORM431`: an external entity is not a template, and `extending` takes templates only; this is said by its name. An external entity may itself extend templates. |
| Managed and external of one name in one module | `ORM432` |
| `@generated`, `@default` on an external entity | allowed; `apply` requires the column to have a default, a generated expression or an identity |
| `@concurrency` | allowed: Goodb counts it in its statements |
| `postgres::extension` (043) | unchanged: an extension belongs to the database, not to an entity |

### With What Landed Beside It

A name of another module is read, told when ambiguous (`ORM043`) and written with a dot in each of these places too:
a parameter typed by a `scalar` or an `alias` (045), a `session` value, the parameters and the result of a `function`
(042), and the `from:` of a collection (047). A scalar that is refused (`ORM323`) gives its name to no other file.

A policy that a template of another module brings reads the `session` values of the module of the entity that extends
it. Both modules declare them: the module of the template, where the template is checked, and that of the entity.

| Of an external entity | Decision |
| --- | --- |
| `@postgres::policy` (041), its own or inherited, in `.goql` or `.goml` | refused (`ORM433`): a policy is made on the table, which this project does not alter |
| `session::name` in units, `@default(session::…)` on members | as on any entity |
| `@postgres::column_type` (044) | the type that the column is compared with, and no other; a domain over it is taken |
| A scalar with a C# type (045) | the column is compared with the base, or with the column type of the scalar |
| `@check` in SQL (061), and every other constraint | not compared, and never made |
| Row level security of the table | not compared: it is its owner's |

### Migrations

`.goml` has the statement:

```goml
external entity platform.Operator {
  id: Uuid @primary;
  name: String;
}
```

It declares the entity or declares it anew, and does nothing to the database. It is what `create` writes when an external
entity is new or changed, and when a managed entity becomes external: the table stays as it is, and the migrations no
longer manage it. `drop entity` of an external entity forgets it, and needs no `--allow-destructive`.

A kept entity (031) that comes back as external is written as `external entity` alone: it brings the entity back and runs
nothing, where `restore entity` would make its foreign keys again in a table that another project has taken over.

The other way, from external to managed, is `adopt entity module.Name { … }`, with the whole declaration: it records the
table as one that the migrations manage and runs nothing. Like a `baseline`, it says that the database has what it says;
a constraint that the table does not have is not created.

A policy (041) is what an `adopt` may not leave unsaid, for the table of another owner has none of Goodb, and a table without
it shows every row:

- `create` writes the `adopt` without the policy, and an `alter entity` after it that adds it. Over a table that has a
  policy of that name the `alter` fails, and nothing is applied. A policy with `to:` is a comment there, as it always is.
- An index is added after the `adopt` in the same way. Where the table has it already, `adopt @index(…)` takes the place
  of `add @index(…)` in that `alter` ([063](../063-indexes/spec.md#adopt-index-an-index-that-the-database-has)).
- An `adopt` that says a policy makes nothing. `script` gives the statements that would make it in comments, where the
  `adopt` stands, with the reason. They are not in the SQL that the history keeps.
- `apply` and `status` say that the policy is missing, by the check of `baseline` (`PolicyReview`), and name the script that
  has its statements. For `status` it is a divergence (`ORM554`).
- A permissive policy that the application left on the table is named by the three, and nothing drops it.

`apply`, `status` and `baseline` look at the database for every external entity of the schema after the last migration,
before anything runs: the table, each declared column, its type, and a default where the declaration needs one. A
difference is `ORM436`: `apply` and `baseline` refuse and name what is missing; `status` reports it. Nullability and
constraints are not compared. A table that a pending migration makes or changes, and a later one declares external, is not looked
for, since it is not there before the run.

The type of a column is compared as the database has it, and a domain as the type under it. A `String` takes `text` and
`character varying` on PostgreSQL, unless the member names a column type; SQLite is compared by the affinity of the
declared type. A declared type that PostgreSQL does not know is a difference like any other. When the database refuses
the question, `apply` refuses (`ORM436` with nothing pending).

## Generator

A file is generated from itself and from the entities that its references reach, without the places where those are
written. Changing a unit, a comment or an unrelated entity of one file generates no entity of another again.

## Diagnostics

| Code | Meaning |
| --- | --- |
| `ORM043` | More than one declaration outside of the module; write `module.Name` |
| `ORM105` | `module::name(…)`; write `module.name(…)` |
| `ORM430` | `external` where no `entity` follows |
| `ORM431` | `extending` an external entity |
| `ORM432` | An entity declared as managed and as external |
| `ORM433` | A policy on an external entity |
| `ORM434` | An alias of a unit with the name of a module that the unit qualifies by |
| `ORM435` | A cycle of `extending` |
| `ORM436` | An external table that differs from its declaration |
| `ORM553` | A parameter typed by an entity whose key has one member: the message names the type of the key |
| `ORM554` | A table of the project without the policy of its entity, in `status` |

## Out Of Scope

- Backlink expressions that take a type do not exist in GoodbQL; a collection member is what reads the other side.
- Reading or writing a table of another database.
