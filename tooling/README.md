# Goodb Tooling

This directory contains editor integrations, grammars, and supporting tooling for the GoodbQL language.

## Structure

- `grammar/` — The portable grammars (Tree-sitter primary + TextMate secondary), of `.goql` files and of migrations
  (`.goqm`). Single source of truth.
- `vscode-goodbql/` — Official VS Code extension (syntax highlighting + language configuration).
- `docs/` — Editor integration guides.

See `docs/editor-integration.md` for usage instructions across different editors and platforms.