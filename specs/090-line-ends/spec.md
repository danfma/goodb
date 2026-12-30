# Feature 090: A New Line Ends an Item

**Feature Branch**: `feat/line-ends`

**Status**: Implemented

## Context

In schemas (`.goql`), units (queries and mutations), and migrations (`.goml`), a new line ends an item. `;` stands
only between two items on the same line, and a comma separates only items inside a list.

```goodbql
module school

session tenant_id: Uuid
scalar Email extending String @max_length(200)

@table("tb_booking")
entity Booking {
  id: Uuid @primary
  tenant_id: Uuid
  student: Student by (tenant_id shared, id)
    @when_deleted(delete)
}

entity Badge { id: Long @primary; owner: User }

mutation add_user(id: Uuid, email: String) {
  insert User u {
    u.id = id
    u.email = email
  }
}

query users() {
  from u in User
  select u { id; label = u.name }
}
```

The generated SQL and C# stay byte-for-byte identical.

## Rules

1. **One item per line**: An item is a declaration without a body (`module`, `scalar`, `session`, `function`,
   `extension`, `alias`), a member, an entity rule (inside `rules { … }`), an assignment (in `insert`, `set`,
   `else insert`, `else update`, `update matched by`), a field of a `select` shape or of `returning`, a `let` binding,
   a command, and a change or statement of a migration.
2. **Semicolons**: `;` separates items on one line. At the end of a line, alone on the next line after an item, or
   before `}`, `;` is accepted silently (no diagnostic) and closes the item without letting a clause continue after it.
   Two items on one line separated only by horizontal whitespace (e.g. `{ u.id = id u.email = email }`) are an error
   (`ORM655`) pointing between the two items.
3. **Commas**: `,` separates only lists: inside `( … )` and `[ … ]` (parameters, arguments, keys, list literals), and in
   clause lists without delimiters (`order by a, b`, `group by a, b`, `except a.x, a.y`, `matched by a.x, a.y`,
   `for update of a, b`, function targets). Between items inside `{ … }` (entity members, `rules`, `insert`, `set`,
   `else update`, `else insert`, `select` shape/projection/composition, `returning` shape, migration blocks), `,` is an
   error (`ORM656`) instructing the user to write a new line or `;`.
4. **Delimiters suppress line breaks**: Inside `( … )` and `[ … ]`, a new line never ends an item (nested `{ … }` and
   subqueries inside `( … )` restore normal item line-ending inside themselves).
5. **Continuation from the next line**: An item continues onto the next line when the next line begins with a token that
   cannot begin an item there: a member annotation (`@…`), `by (` (whereas `by:` begins a member named `by`), `?`, a
   binary operator, `.`, or a clause continuation word (`where`, `set`, `returning`, `else`, `order`, `take`, `skip`,
   `matched`, `having`, `group`, `select`, `join`, `left`, `on`, `in`, `when`, `into`, `if`, `except`, `run`, `{`, …).
6. **Continuation from the end of a line**: An item also continues when its line ends with a token that requires more: a
   binary operator, `=`, `:`, `extending`.
7. **Top-level annotations**: Outside an entity, `@` at the start of a line belongs to the declaration below it (just as
   `@table` precedes an entity). Annotations on `module`, `scalar`, `session`, `function`, or `extension` stand on the
   same line as the declaration; their arguments may wrap inside parentheses.
8. **Comments**: A comment (`// …`, `# …`) ends with its line and never joins two lines. A block comment (`/* … */`)
   that spans a line break ends the line; one on a single line does not.
9. **`sql` blocks**: The body of a `sql` block is SQL and is unchanged; `;` inside a `sql` block belongs to SQL.

## Decided Edge Cases

1. **`let` followed by any clause on the same line** (changed on 2026-12-30 by #132; before, every clause took a `;`):
   A clause may follow a `let` on the same line, as it may follow every other clause: `where`, `join`, `left join`,
   `order by`, `skip`, `take`, `for`, `select`. Only two `let` on one line take a `;` between them, as two items do. A
   new line and `;` stay right everywhere.
   - Valid: `from u in User let a = 1 where a > 0 select u`
   - Valid: `from u in User let a = 1; where a > 0 select u`
   - Valid: `query q() { let a = 1 select a }`
   - Error (`ORM655`, pointing between `1` and `let`): `query q() { from u in User let a = 1 let b = 2; select u }`
2. **Block-ended items in mutations and migrations vs top-level `.goql` declarations**:
   A command of a mutation (`insert`, `update`, `delete`, `with`, `atomic`), and a change or statement of a migration
   (including `create entity { … }`, `alter entity { … }`, `alter module { … }`, `declare { … } run { … }`, `sql { … }`,
   data statements), is an item even when it ends with `}`: two on one line require `;`.
   - Valid: `insert A a { a.id = 1 }; insert B b { b.id = 2 }`
   - Error (`ORM655`): `insert A a { a.id = 1 } insert B b { b.id = 2 }`
   - Valid: `create entity A { id: Int @primary }; create entity B { id: Int @primary }`
   - Error (`ORM655`): `create entity A { id: Int @primary } create entity B { id: Int @primary }`
   - Valid: `sql { SELECT 1; }; sql { SELECT 2; }`
   - Error (`ORM655`): `sql { SELECT 1; } sql { SELECT 2; }`
   A top-level declaration with a body in a `.goql` file (`entity`, `abstract entity`, `external entity`, `trait`,
   `record`, `query`, `stream query`, `mutation`, `group`) is not a bodyless item and needs nothing after its `}`:
   - Valid: `entity A { id: Int @primary } entity B { id: Int @primary }`
3. **Stage 1 rollout**:
   All refusals that break existing repository files (commas between `{ … }` items in units, two items on one line
   without `;` in units and after migration block statements, and strict Rule 7 before `;`) are enabled together in the
   final commit of Stage 1 alongside the converter, keeping all earlier commits green.

## Tooling, Migrations, and Editors

- **Parser & error recovery**: Both `.goql` and `.goml` parsers share one line-ending mechanism (`ItemEnd`). Error
  recovery stops at line boundaries so a missing `}` or half-written member does not swallow the following item.
- **Converter (`tooling/convert-annotations`)**: Adds missing `;` or line breaks where needed, replaces commas between
  `{ … }` items with `;` or new lines, moves Rule 7 annotations onto their declaration line, and removes trailing `;` at
  ends of lines. Preserves comments, `sql` blocks, C# strings, and Markdown; idempotent.
- **Applied migrations**: Existing `.goml` files with trailing `;` remain valid without changing their hash. Applied
  `.goml` files invalidated by the breaking rules (e.g. comma- or space-separated assignments on one line) are converted
  with `convert-annotations`, locked with `goodb migration lock`, and re-recorded on existing databases without touching
  tables or rows: from the last recorded migration back to the first converted one, every one is forgotten
  (`goodb migration mark <name> --forget`), then each is marked again (`--applied`) in the order of the files, with no
  `apply` in between. `migration create` sees no diff between a schema with `;` and the same schema without.
- **Grammars & Language Server**: `goodbql-tree-sitter` (with external scanner), `goml-tree-sitter` (sharing the
  line-end mechanism), TextMate grammars, and Language Server completion (offering item starters after a complete line).
- **Authoring & Docs**: `migration create`, diagnostic suggestions, `llms.txt`, guides, `README.md`, samples, and
  diagnostic examples use the new line-ended form.

## Diagnostics

| Code | Meaning |
| --- | --- |
| `ORM655` | Two items on one line without `;`, pointing between the two items (Rule 2) |
| `ORM656` | A comma used between items inside `{ … }` instead of a new line or `;` (Rule 3) |
