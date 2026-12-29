# Feature Specification: Annotations

**Feature Branch**: `028-annotations`

**Created**: 2026-12-25

**Status**: Implemented

**Input**: "Replace `{ constraint …; annotation …; }`, `db(…)` and entity-level `constraint … on (…)` by `@name` or
`@name(arguments)` before the declaration."

> **Amended by 038.** The annotations of what declares one thing in a line (a member, a `scalar`, a `module`) follow its
> type or name; those of an `entity`, an `abstract entity` and a `trait` stay in front. The text below shows that place.
>
> **Amended by 085.** Before an `entity` only `@table` remains; entity-level `primary`, `unique`, `check`, `index`, and
> `policy` move into a `rules { ... }` block at the end of the body, without `@`. Single-own-member rules belong on the
> member (including `@unique` on a to-one reference); `where:` and `include:` belong only in `rules`.

## Context

A schema says the same kind of thing in three places: a block after a member, `db(…)` after a name, and statements among the members of
an entity. One form replaces them, `@name`, as the decorators of TypeScript.

```goodbql
module sales @schema("sales");

scalar Money extending Decimal @min(0);

@table("tb_clientes", schema: "public")
entity Customer {
  id: Long @primary @column("cod_cliente");

  name: String @column("razao_social") @max_length(120);

  email: String? @unique(name: "clientes_email_key");
}

@table("tb_notas", schema: "fiscal")
@unique(customer, number)
@check(issued_at <= due_at, name: "notas_datas")
entity Invoice {
  id: Long @primary;
  number: Int;
  issued_at: Date;
  due_at: Date;
  customer: Customer @column("cliente_ref");
  total: Money;
}

@primary(invoice, position)
entity InvoiceLine { invoice: Invoice; position: Int; description: String; }
```

## Requirements

### Form

- **FR-001**: An annotation is `@name` or `@name(arguments)`, written after the name of a `module`,
  after the type of a `scalar` or a member, and before an `entity`, an `abstract entity` or a `trait` (038).
  A member and a scalar end in `;` and have no block.
- **FR-002**: Over a member or a scalar an annotation is about it and lists no member. Over an entity, `@primary`, `@unique` and `@check`
  say which members: `@primary` and `@unique` by identifiers, `@check` by the expression. Every name is checked (`ORM031`).
- **FR-003**: Positional arguments come first. The named ones are `name:` (what `as` did), on every constraint, and `schema:`, in
  `@table`. Both take a text.
  Arguments are separated by `,` as in C#: none ends them, and empty parentheses may stay where no argument is needed.
- **FR-004**: The constraints are `@primary`, `@concurrency`, `@unique`, `@check`, `@one_of`, `@min`, `@max`, `@min_exclusive`,
  `@max_exclusive`, `@min_length`, `@max_length`, `@length`, `@range` and `@regex`, with the meaning they had. The others are
  `@column("…")` on a member or a to-one reference, `@table(…)` on an entity (`@table("t")`, `@table("t", schema: "s")`,
  `@table(schema: "s")`) and `@schema("…")` on `module`.
- **FR-005**: Constraints and `@column` are inherited from an abstract entity, as before. `@table` is not: an abstract entity has no table.

### Errors

- **FR-006**: An annotation where it has no meaning is `ORM036`. That covers `@unique(a, b)` over a member and `@unique` or `@primary`
  with no member over an entity, and the message says what to write; `@table` on an abstract entity; a constraint on a reference; anything
  on a collection; and any annotation over a `query`, a `mutation` or a `group`, over which none exists yet.
- **FR-007**: An unknown annotation is `ORM106` and names the closest one.
- **FR-008**: One that can be there once, written twice over one declaration, is `ORM107`. All can be there once, save `@check`, and save
  `@unique` over an entity.
- **FR-009**: An annotation with no declaration after it is `ORM108`, one for each.
- **FR-010**: Wrong arguments are `ORM109`: an unknown or repeated named one, a positional one after a named one, a text
  where a member is named, a `,` before the `)`, an empty database name, or too few or too many for `@column`, `@table` and
  `@schema`, which take one, `@table` also none with a `schema:`. What a constraint takes is `ORM118`: `@min`, `@max`,
  `@min_exclusive`, `@max_exclusive`, `@min_length`, `@max_length`, `@length` and `@regex` take one value; `@range` two;
  `@one_of` one or more; `@primary`, `@concurrency` and `@unique` none over a member; `@check` an expression, which is read
  as the one of `where`. Only `, name: "…"` may follow that expression; anything else is one `ORM001`. After parentheses
  that cannot be read, reading goes on past their `)`.
- **FR-011**: Each old form is one `ORM105` that shows the new text of that declaration, and no other diagnostic. This includes the
  modifiers removed in 012 (`primary`, `concurrency`, `db("…")` after a type). `ORM029` and `ORM035` are retired.

### Database prefix

`database::thing` exists in that database only, as `std::now()` belongs to `std`. The names are `postgres` and `sqlite`,
and neither is reserved. Migrations write `postgres::sql { … }` ([031](../031-migration-language/spec.md#sql)).

- **FR-016**: `@database::name(…)` parses wherever an annotation does, before or after what it describes, in schemas and
  in migrations.
- **FR-017**: **Only what changes the database without changing the C# or the meaning of the model may take a prefix.**
  So `@primary`, `@generated`, `@default`, `@concurrency` and `@unique` never do. The catalogue of annotations says, for
  each one, which databases it takes. `@policy` (041) is the first to take one, `postgres::`: the C# is the same with
  it, and a call without the values of the session is refused on every database; only what the database holds differs.
- **FR-018**: A prefix on an annotation that takes none is `ORM381`, which says that it concerns the model and not one
  database. An unknown database is `ORM380`, which lists the databases; an unknown annotation behind a prefix is `ORM382`,
  which lists the annotations. A known annotation is then read as if it had no prefix, so that nothing else follows.

A schema without a prefix gives the SQL, the C#, the snapshot and the hashes it gave before.

### Output

- **FR-012**: The SQL, the C#, the schema snapshot and the content hashes of migrations MUST NOT change for a converted schema.
- **FR-013**: A composite primary key (`@primary` over an entity with two or more members) MAY name required to-one references, which
  stand for their columns, as `@unique` does. It was refused before, and the example above needs it. A key of one reference stays refused.

### Converter

- **FR-014**: `tooling/convert-annotations` MUST rewrite the old forms of `.goql` files, of GoodbQL inside C# string literals and of
  Markdown code blocks, keeping comments, blank lines and everything else. A converted file is left as it is. A C# string that cannot be read
  with certainty (its end or that of a hole not found, an escape C# does not have) MUST be left as it is and reported.
- **FR-015**: What it cannot convert without changing the generated code, it MUST leave as it is and report: an entity-level statement
  in a fragment without its `entity`, a member-level constraint with `on (…)`, and an entity-level constraint other than `primary`, `unique`
  or `check`.

## Breaking change

A schema written for an earlier version does not build. `dotnet run tooling/convert-annotations/convert-annotations.cs -- <files>`
rewrites it.

The constitution asks for a deprecation of at least one MINOR version before a removal. This change does not give one:
the owner asked for the old forms to be removed at once, each with the new text in its error, and for a converter.

## Limits

- A query parameter, a `query`, a `mutation` and a `group` take no annotation.
- A composite key still has no foreign key and no identity equality, as before.
