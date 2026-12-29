# Feature 090: A New Line Ends an Item

**Feature Branch**: `feat/line-ends`

**Status**: In progress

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
   `else insert`), a field of a `select` shape or of `returning`, a `let` binding, a command, and a change or statement
   of a migration.
2. **Semicolons**: `;` separates items on one line. At the end of a line or before `}`, `;` is accepted silently (no
   diagnostic). Two items on one line separated only by horizontal whitespace (e.g. `{ u.id = id u.email = email }`) are
   an error pointing between the two items.
3. **Commas**: `,` separates only lists: inside `( … )` and `[ … ]` (parameters, arguments, keys, list literals), and in
   clause lists without delimiters (`order by a, b`, `group by a, b`, `except a.x, a.y`, function targets). Between items
   inside `{ … }` (entity members, `rules`, `insert`, `set`, `select` shape, `returning` shape, migration blocks), `,`
   is an error instructing the user to write a new line or `;`.
4. **Delimiters suppress line breaks**: Inside `( … )` and `[ … ]`, a new line never ends an item.
5. **Continuation from the next line**: An item continues onto the next line when the next line begins with a token that
   cannot begin a new item in that context: a member annotation (`@…`), `by (` (whereas `by:` begins a member named
   `by`), `?`, a binary operator, `.`, or a clause continuation word (`where`, `set`, `returning`, `else`, `order`,
   `take`, `skip`, `matched`, `having`, `group`, `select`, `join`, `left`, `on`, `in`, etc.).
6. **Continuation from the end of a line**: An item also continues when its line ends with a token that requires more: a
   binary operator, `=`, `:`, `extending`.
7. **Top-level annotations**: Outside an entity, `@` at the start of a line belongs to the declaration below it (just as
   `@table` precedes an entity). Annotations on `module`, `scalar`, `session`, `function`, or `extension` stand on the
   same line as the declaration; their arguments may wrap inside parentheses.
8. **Comments**: A comment (`// …`) ends with its line and never joins two lines.
9. **`sql` blocks**: The body of a `sql` block is SQL and is unchanged; `;` inside a `sql` block belongs to SQL.

## Tooling, Migrations, and Editors

- **Parser & error recovery**: Both `.goql` and `.goml` parsers use a single line-ending mechanism. Error recovery uses
  line boundaries so a missing `}` or half-written member does not swallow the following item.
- **Converter (`tooling/convert-annotations`)**: Adds missing `;` or line breaks where needed, replaces commas between
  `{ … }` items with `;` or new lines, moves rule-7 annotations onto their declaration line, and removes trailing `;` at
  ends of lines. Preserves comments, `sql` blocks, C# strings, and Markdown; idempotent.
- **Applied migrations**: Previously applied `.goml` files carry a content hash; old files affected by this syntax change
  remain readable without forcing a database change. `migration create` sees no diff between a schema with trailing `;`
  and the same schema without.
- **Grammars & Language Server**: `goodbql-tree-sitter` (with external scanner), `goml-tree-sitter` (sharing the
  line-end mechanism), TextMate grammars, and Language Server completion (offering item starters after a complete line).
- **Authoring & Docs**: `migration create`, diagnostic suggestions, `llms.txt`, guides, `README.md`, samples, and
  diagnostic examples use the new line-ended form.

## Diagnostics

Diagnostics allocated in the range `ORM655`–`ORM659`:

- Two items on one line without `;` (rule 2), pointing between the two items.
- Comma used between items inside `{ … }` instead of a new line or `;` (rule 3).
- Additional syntax diagnostics in `ORM655`–`ORM659` as needed by the parser rules.
