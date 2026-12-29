# Feature Specification: Annotations After The Type, And `.goml`

**Status**: Implemented

> **Amended by 085.** Before an `entity` only `@table` remains; entity-level `primary`, `unique`, `check`, `index`, and
> `policy` move into a `rules { ... }` block at the end of the body without `@`, and `.goml` `alter entity` uses
> unprefixed `add`/`remove`/`adopt` rule lines. Single-own-member rules belong on the member; `where:` and `include:`
> belong only in `rules`.

## Context

An annotation in front of a member puts the least important word first: the names of the members of an entity do not line
up, and the type, which most annotations are about, comes after them. No package was ever published, so the old place is
removed at once, with an error that shows the new text and a converter.

## The rule

What declares **one thing** in a line takes its annotations after its type or name and always ends in `;`. What opens a
block (`entity`, `abstract entity`, `trait`) keeps them in front. There is one accepted place for each.

```goodbql
module sales @schema("vendas");

scalar Money extending Decimal @min(0);

@table("tb_clientes")
@unique(name, email)
entity Customer {
  id: Long @primary @generated;
  name: String @max_length(120);
  email: String? @unique;
  owner: User? @column("cod_dono");

  code: String @unique
    @column("cod_cliente")
    @regex("^[A-Z]{3}[0-9]+$");
}
```

```goml
create module sales @schema("public");
alter module sales @schema("shop");

create entity Customer {
  id: Int @primary;
}

alter @table("tb_customer") entity Customer {
  add mobile: String @column("cel") = "none";
  add @unique(mobile);
}
```

- A member is `name: Type[?] {annotation} [= value];`. The `= value` of a migration comes last: it is of the statement,
  not of the member. `remove @schema;` and the other removals do not change.
- A member is written on one line while that has at most 100 columns. A longer one keeps the first annotation on the line
  and puts each other one on a line of its own, indented by one more level. `migration create` writes it so.

## Refused: braces after a member

A block after a member (`code: String { @unique; … }`) was considered. An editor folds the lines that are indented under
the first one without braces, and 302 of 330 annotated members have a single annotation, for which a block is noise.

## Errors

No new code.

- **FR-001**: An annotation in the old place (before a member, a `scalar` or a `module`, in both languages) is **one**
  `ORM105` for the declaration, however many annotations it has, that shows the whole declaration as it has to be written.
  It is applied all the same, so nothing follows from it. Annotations on both sides of one member are in that one error,
  in the order read. A repeated one is still `ORM107`.
- **FR-002**: The much older forms (`{ constraint … }`, `db("…")`, `primary` after a type) show the new place too.
- **FR-003**: An annotation after the name of an entity or a trait is `ORM036`, which says that it goes before.
- **FR-004**: An annotation after the `= value` of a migration is `ORM230`, which says that it goes before.
- **FR-005**: A diagnostic whose place was a name keeps it. One whose place was an annotation is at its new place.

## `.goml`

The files of migrations are `.goml`, and their language is the **Goodb Migration Language** (it was `.goqm`). A file of
the directory of migrations that still ends in `.goqm` is `ORM234` with its new name.

## Converter

`tooling/convert-annotations` rewrites `.goql`, `.goml`, GoodbQL in C# strings and Markdown code blocks, from the 028 form
and from the older ones.

- It keeps comments: one between an annotation and its member goes before the member.
- A converted file is left as it is, so it can run again over any tree.
- A migration that it changes has another hash: it says to run `goodb migration lock`.

## What does not change

The generated C#, the SQL, the schema snapshots and the text of queries. The source text of a schema that the generated
code carries for the tool is the text of the file, so it changes with the file.

## Grammars

Both tree-sitter grammars read the new place, and read an `@` alone, so that a half-written annotation does not take the
color of the next member.
