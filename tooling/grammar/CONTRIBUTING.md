# Contributing to the GoodbQL Grammar

This directory contains the canonical grammars for GoodbQL.

## Structure

- `goodbql-tree-sitter/` — Primary grammar (Tree-sitter) of `.goql` files
- `goodbql-migration-tree-sitter/` — That of migrations (`.goqm`). It extends the grammar of `.goql`, so that members,
  types, annotations and expressions are written once, and the words of migrations are no keywords in a schema
- `goodbql-textmate/` — Secondary grammars (TextMate) for VS Code baseline and GitHub fallback
- `fixtures/` — Sources that the validation parses

## Migrations

The grammar follows the parser of the compiler (`MigrationParser`), which is what decides.

The end of a `sql` block is found by `goodbql-migration-tree-sitter/src/scanner.c`, which is the compiler's `SqlReading`
written in C: **a change in the one is a change in the other**. Its cases are in `test/corpus/sql_blocks.txt`, taken from
the tests of the compiler's scanner. A block for both databases that they would end at different places is read to the
later end, as the compiler does; it says `ORM238` there, and the editor says nothing.

Where the `;` before a `sql` block is missing, the tree-sitter grammar goes on without an error, so that the body is
still read as SQL. The compiler reports it. A block written where no statement can stand, as inside the braces of an
entity, or one that names an unknown database after a missing `;`, is an error here, and its body may be read as GoodbQL.

## When to Update the Grammar

Update the grammar whenever new syntax is added to GoodbQL (new keywords, constructs, expression forms, etc.).

The Tree-sitter grammar is considered the source of truth for new features.

## Process for Language Changes

1. Add support in the Tree-sitter grammar first (`grammar.js` + relevant `.scm` queries).
2. Port the equivalent support to the TextMate grammar.
3. Update tests / example files.
4. Update the VS Code and Zed extensions if needed.
5. Update documentation.

## Future GitHub Linguist Contribution

We plan to contribute the Tree-sitter grammar to [github-linguist/linguist](https://github.com/github-linguist/linguist).

Before opening a PR:

- Ensure the grammar passes `tree-sitter test`.
- Provide a good set of sample files in `samples/` or `test/`.
- Follow Linguist's current contribution guidelines (especially the Tree-sitter section).
- Update this file with the Linguist PR link once submitted.

Current status: Not yet contributed (as of 2026).

## Testing

A basic validation script exists at `validate-grammar.sh`.

For full Tree-sitter testing, run `tree-sitter generate && tree-sitter test` inside the directory of each grammar, or
`validate-grammar.sh` with the `tree-sitter` CLI on the path (`CC` names the C compiler it uses).