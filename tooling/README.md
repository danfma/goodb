# Goodb Tooling

This directory contains editor integrations, grammars, and supporting tooling for the GoodbQL language.

## Structure

- `grammar/` — The portable grammars (Tree-sitter primary + TextMate secondary), of `.goql` files and of migrations
  (`.goml`). Single source of truth.
- `zed-goodbql/` — The Zed extension.
- `orca-goodbql/` — The Orca plugin, which colors the files with copies of the TextMate grammars.
- `docs/` — Editor integration guides.

See `docs/editor-integration.md` for usage instructions across different editors and platforms.