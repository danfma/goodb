# Feature Specification: A default that calls a function of another module

**Feature Branch**: `072-defaults-across`

**Status**: Implemented

It joins 049 (references across modules) and 066 (`@default(f())`).

```goql
module platform;
function new_id(): Uuid = postgres::"pg_catalog.uuidv7";
trait Identified { id: Uuid @primary @default(new_id()); }
```

```goql
module academic;
entity Menu extending platform.Identified { name: String; }
```

## Rules

1. The function of a default is the one that the module **where the default is written** declares. An entity that inherits
   the default declares nothing, and a function of the same name in its module changes nothing.
2. `@default(platform.new_id())` calls that function, as `platform.new_id()` does in a unit (049). A function has no lookup
   over the project: without a module it is of the module where it is written. `platform::new_id()` is refused (`ORM156`).
3. The rules of 066 are unchanged: literals as arguments, the type and the nullability of the result, one member alone as
   a key.
4. Migrations. A replayed entity has no trait, so it writes `@default(platform.new_id())` for a function of another module
   and `@default(new_id())` for one of its own, as before: files that exist replay to what they did, with the same
   `migrations.lock`. `create function` comes before what calls it, whatever the order of the modules. `alter function`,
   `drop function` and `drop module` see the callers of every module, `keep module` is refused while a live entity of
   another module calls one of its functions, a live entity does not call a function of a kept module, and
   `rename module` changes the calls.
5. Renaming a module without changing its functions gives no migration of the defaults beyond the rename.

`migration create` follows the same rules: while a default that stays calls a function of a module that left the schema,
`keep module` is written as a comment for a person to order, and a restored entity whose defaults call a kept module
restores it first, and keeps it again at the end when no default calls it any more. A column that stays may call it for good, and then each `create` writes that comment again, as it does
for a function that the schema no longer declares.

A function that moved is one that a module declares no more while another module of the schema declares it with the same
signature and database names. `create` ends the former declaration, which runs no SQL: it writes `drop function` at the
end of the migration where no default that the migrations give calls it any more. Where only what is kept
does, the migration that takes the last member of a live entity off it asks once, with `todo;` and the statement in a
comment. `create` writes nothing while a member calls it, as that of a blocked entity, or afterwards while only what is
kept calls it, and writes the `drop function` once nothing does.

The physical `DEFAULT` of a column is the same text as before.

## Outside this feature

`rename entity` from one module to another does not rewrite its calls: an unqualified one then means the module the entity
arrived in, as before, and replay refuses it (`ORM236`) unless that module declares the function or the default names one.
