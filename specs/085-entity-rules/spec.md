# Feature Specification: Entity Rules Block

**Feature Branch**: `feat/entity-rules`

**Status**: Implemented

## Context

Annotations before an `entity`, `abstract entity`, or `trait` name members that the reader has not seen yet and obscure
the structure of the entity. Everything about multiple members or about rows moves into a single `rules` block at the
end of the entity body, after its members, which editors can fold.

```goodbql
@table("bookings")
entity Booking {
  id: Uuid @primary;
  tenant_id: Uuid;
  room_code: String;
  starts_at: DateTime;
  ends_at: DateTime;
  student: Student @when_deleted(delete);

  rules {
    unique(room_code, starts_at);
    check(starts_at < ends_at);
    index(tenant_id, starts_at desc);
    postgres::policy(tenant_id == session::tenant_id);
  }
}
```

## Form

1. `@` is used only for annotations beside what they annotate: a member, a `scalar`, a `module`, an extension, a
   function parameter/result, a session value, or `@table` before an `entity`. Inside `rules { ... }` there is no `@`
   and no `_`; each rule is a declaration ending in `;`.
2. `rules` accepts every entity-level rule except `@table`: `primary`, `unique`, `check`, `index`, `policy`, and the
   database-prefixed `postgres::index`, `postgres::policy`, `postgres::check`, and `sqlite::check`. Arguments are
   unchanged (`name:`, `where:`, `language:`, `using:`, `include:`, `for:`, `to:`, `force:`).
3. Before an `entity`, only `@table(...)` is allowed. Every name inside a rule is a schema name: a member,
   `reference.part`, or a reference (standing for all of its columns).
4. Each `entity`, `abstract entity`, or `trait` may have at most one `rules { ... }` block, placed after its last
   member. Inheritance is unchanged.
5. `rules`, `unique`, `primary`, `check`, `index`, `policy`, etc. remain contextual and free as member or entity names
   (`rules: String;` is a valid member).
6. Member annotations remain `@`-prefixed after the type (`email: String @unique;`).
7. **One place**: What names a single member declared by the entity itself is written on that member; everything else
   belongs in `rules`.
   - A to-one reference accepts `@unique` (with optional `name:`) and `@index` / `@postgres::index(using: ...)` over all
     of its columns (`student: Student @unique;`).
   - `where:` and `include:` are valid only in `rules`; writing them on a member annotation is `ORM624`.
   - `using:` names no other member, so `@postgres::index(using: "gin")` stays on the member; writing
     `postgres::index(m, using: "gin");` in `rules` over one own member without `where:`, `include:`, or `desc` is
     `ORM623`.
   - `primary`, `unique`, `index`, `postgres::index(using:)`, and GoodbQL `check` in `rules` that name one own member
     alone are `ORM623`.
   - Rules over inherited members, `desc`, `where:`, `include:`, `reference.part`, `primary(ref)`, 0- or multi-member
     `check`, SQL `check` (`language: "sql"`, allowed in either place because SQL is not parsed), and `policy` stay in
     `rules`.

## Migrations (`.goml`)

- `create entity`, `adopt entity`, and `external entity` use the same body with `rules { ... }`, and place single-member
  rules on the member itself.
- `alter entity` uses one unprefixed rule change per line, with no `rules` block: `add unique(room_code, starts_at);`,
  `remove unique(room_code, starts_at);`, `adopt index(tenant_id);`, `add postgres::policy(...);`,
  `remove postgres::policy(...);`, `remove primary(...);`, `remove check(name: "...");`, `remove index(name: "...");`,
  `remove @table;`, `remove constraint "...";`.
- The generated SQL is unchanged byte for byte.

## Diagnostics

- **ORM105**: Entity-level annotations (other than `@table`) written before `entity`, `abstract entity`, `trait`,
  `create entity`, `adopt entity`, or `external entity`, `@`-prefixed rules inside `rules { ... }`, and `@`-prefixed
  rules after `add`, `remove`, or `adopt` in `alter entity`.
- **ORM620**: A member declared after the `rules { ... }` block.
- **ORM621**: A second `rules { ... }` block on the same entity or trait.
- **ORM622**: An empty `rules { }` block.
- **ORM623**: A rule inside `rules { ... }` that names one own member alone and belongs on that member.
- **ORM624**: `where:` or `include:` written on a member annotation instead of in `rules { ... }`.

## Converter

`tooling/convert-annotations` rewrites `.goql`, `.goml`, `.md`, and `.cs` from entity-prefix annotations and member
`where:`/`include:` into `rules { ... }`, moves single-own-member rules onto their members, and rewrites `.goml`
`create`/`adopt`/`external`/`alter entity` statements.
