# GoodbQL for Zed

Syntax highlighting support for GoodbQL (`.goql` files) and its migrations (`.goqm` files) in the Zed editor.

## How Zed loads the grammar (important)

Zed does **not** support local or `file://` grammar paths. It clones the grammar from a git
**`repository`** at a pinned **`commit`** and compiles `src/parser.c`. Because our grammar lives in
a subdirectory of this monorepo, `extension.toml` uses:

```toml
[grammars.goodbql]
repository = "https://github.com/danfma/goodb"
path = "tooling/grammar/goodbql-tree-sitter"
commit = "<full SHA pushed to GitHub>"
```

Migrations have a second grammar, `goodbql_migration`, from `tooling/grammar/goodbql-migration-tree-sitter`, declared the
same way. A pinned `commit` **must be pushed to GitHub** and must contain the grammar's `src/parser.c` (the committed,
generated parser) and, for migrations, its `src/scanner.c`.

## Installing as a dev extension

1. Push your branch so the grammar commit is on GitHub, then set `commit` of both grammars in `extension.toml`
   to that SHA:
   ```sh
   git push origin <branch>
   git rev-parse origin/<branch>        # copy this SHA into extension.toml, in each [grammars.…].commit
   ```
2. In Zed, open the Command Palette (`Cmd+Shift+P`).
3. Run **zed: install dev extension**.
4. Select the folder `tooling/zed-goodbql/`.

If install fails, the usual causes are: missing `schema_version`, a `commit` that is not on the
remote, or a `commit` whose `path` does not contain `src/parser.c`.

## Regenerating the parser

The grammar source is `tooling/grammar/goodbql-tree-sitter/grammar.js`, and that of migrations, which extends it,
`tooling/grammar/goodbql-migration-tree-sitter/grammar.js`. After editing either, generate both (the second takes rules
from the first):

```sh
cd tooling/grammar
(cd goodbql-tree-sitter && tree-sitter generate)             # regenerates src/parser.c and friends (commit them)
(cd goodbql-migration-tree-sitter && tree-sitter generate)
bash validate-grammar.sh      # parses fixtures + real samples, runs the tests and validates the queries
```

Commit and push the regenerated `src/parser.c`, then bump the `commit` SHA in `extension.toml`. The queries under
`languages/` are copies of those of the grammars; the validation script compares them.

## Features

- Syntax highlighting via the shared Tree-sitter grammar (keywords, types/entity names, members,
  parameters, strings, numbers, comments).
- Bracket matching and `#` line comments.
- Automatic recognition of `.goql` and `.goqm` files.
- In a migration, the body of a `sql` block is highlighted as SQL by injection. Zed has no SQL of its own: install its
  **SQL** extension for that. Without it the body has no colour, and the rest of the file is as usual.

## Status

Early implementation — syntax highlighting only. Outline/runnables and richer queries can be added
later via additional `.scm` files.
