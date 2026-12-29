# GoodbQL for Zed

Support for GoodbQL (`.goql` files) and its migrations (`.goml` files) in the Zed editor: highlighting, the diagnostics
of the build while a file is written, and the colors of names by what they are.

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

Migrations have a second grammar, `goml`, from `tooling/grammar/goml-tree-sitter`, declared the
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
`tooling/grammar/goml-tree-sitter/grammar.js`. After editing either, generate both (the second takes rules
from the first):

```sh
cd tooling/grammar
(cd goodbql-tree-sitter && tree-sitter generate)             # regenerates src/parser.c and friends (commit them)
(cd goml-tree-sitter && tree-sitter generate)
bash validate-grammar.sh      # parses fixtures + real samples, runs the tests and validates the queries
```

Commit and push the regenerated `src/parser.c`, then bump the `commit` SHA in `extension.toml`. The queries under
`languages/` are copies of those of the grammars; the validation script compares them.

## Features

- Syntax highlighting via the shared Tree-sitter grammar (keywords, types/entity names, members,
  parameters, strings, numbers, comments).
- Bracket matching and `#` line comments.
- Automatic recognition of `.goql` and `.goml` files.
- In a migration, the body of a `sql` block is highlighted as SQL by injection. Zed has no SQL of its own: install its
  **SQL** extension for that. Without it the body has no colour, and the rest of the file is as usual.

## The language server

The diagnostics come from `goodb-language-server` (`src/Goodb.LanguageServer`). The first of these that there is runs:

1. `lsp.goodbql.binary.path`, of Zed's settings or of the project's `.zed/settings.json`.
2. The local .NET tool, when `.config/dotnet-tools.json` of the open folder, or else `dotnet-tools.json` of its root, has
   the command `goodb-language-server`. A project that names it never gets another one: a tool that was not restored is
   an error that asks for `dotnet tool restore`. The extension sees only the open folder, and in it only what Zed has
   indexed; a project opened by one of its subfolders is served as if it named no tool.
3. `goodb-language-server` in the `PATH`.

Nothing is downloaded: the server is installed as a .NET tool, from `0.1.0-alpha.2`, or built from a clone. [How to turn it on](../../docs/guides/language-server-zed.md).

The extension is Rust, compiled by Zed to WebAssembly, so installing it needs `rustup`. To check it:

```sh
cargo test
cargo clippy --all-targets -- -D warnings
cargo build --release --target wasm32-wasip2
```

## Status

Highlighting, diagnostics, semantic tokens, go to definition, hover, completion, references, highlights of a name and
the symbols of a file, the last five of `.goql` files. Nothing else of the language server protocol yet
(specs/039). The tokens are used only when the user sets `semantic_tokens` to `combined` for the language
([the guide](../../docs/guides/language-server-zed.md#4-turn-on-the-colors-of-the-server)); their styles are in
`languages/goodbql/semantic_token_rules.json`.
