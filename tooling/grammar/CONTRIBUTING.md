# Contributing to the GoodbQL Grammar

This directory contains the canonical grammars for GoodbQL.

## Structure

- `goodbql-tree-sitter/` — Primary grammar (Tree-sitter) of `.goql` files
- `goml-tree-sitter/` — That of migrations (`.goml`). It extends the grammar of `.goql`, so that members,
  types, annotations and expressions are written once, and the words of migrations are no keywords in a schema
- `goodbql-textmate/` — Secondary grammars (TextMate), for editors that read them and as a GitHub fallback
- `examples/` — A few short files that show most of the language. Tests of `Goodb.Language` and of the generator read them
- `fixtures/` — Sources that the validation parses

## Migrations

The grammar follows the parser of the compiler (`MigrationParser`), which is what decides.

The end of a `sql` block is found by `goml-tree-sitter/src/scanner.c`, which is the compiler's `SqlReading`
written in C: **a change in the one is a change in the other**. Where a body ends is listed once, in
`tests/Goodb.Language.Tests/Migrations/sql-block-cases.json`: `validate-grammar.sh` makes
`test/corpus/sql_block_cases.txt` from it (with `jq`), so a case is added to the list and never to that file. The tests
of the compiler's scanner read the same list. What is in front of a block, and the comments around it, are in
`test/corpus/sql_blocks.txt`. A block for both databases that they would end at different places is read to the
later end, as the compiler does; it says `ORM238` there, and the editor says nothing.

What stands in front of the `{` follows the compiler's `SqlBlockHeader`: `sql {`, `postgres::sql {` and
`sqlite::sql {`. Neither database is a reserved word. The `sql(postgres) {` of before is an error here; the compiler reports
it as `ORM105`. An annotation is read with any word before `::`, and the compiler says which databases and annotations
there are.

The injected SQL is `sql` for every block in Tree-sitter, for want of a grammar of each database that editors share. The
TextMate grammar adds `meta.dialect.postgres` or `meta.dialect.sqlite` to the body of a block of one database.

Where the `;` before a `sql` block is missing, the tree-sitter grammar goes on without an error, so that the body is
still read as SQL. The compiler reports it. A block written where no statement can stand, as inside the braces of an
entity, or one that names an unknown database, is an error here, and its body may be read as GoodbQL.

## Line ends

Where an item ends is decided by the compiler (`ItemEnd`), and by `src/scanner.c` of each grammar. The examples are listed once, in
`tests/Goodb.Language.Tests/LineEnds/line-end-cases.json`: `validate-grammar.sh` holds each text to the tree of what it means, and each
refused one to an error. A new continuation is added as [the page of the language](../../contributing/language.md) says.

## When to Update the Grammar

Update the grammar whenever new syntax is added to GoodbQL (new keywords, constructs, expression forms, etc.).

The Tree-sitter grammar is considered the source of truth for new features.

## Process for Language Changes

1. Add support in the Tree-sitter grammar first (`grammar.js` + relevant `.scm` queries).
2. Port the equivalent support to the TextMate grammar.
3. Update the tests and `examples/`: the highlight tests of Tree-sitter, and the `.scopes` files of the TextMate
   grammars. A table that changes in `examples/schema.goql` changes in `examples/migrations/` and in
   `tests/Goodb.Language.Tests/Replay/Schemas/examples.goml` as well.
4. Update the Zed extension if needed. Copy a changed TextMate grammar to `tooling/orca-goodbql/syntaxes/`, and raise
   the `version` of `tooling/orca-goodbql/orca-plugin.json`.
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

`validate-grammar.sh` runs everything. It needs `jq`; `node` and `npm` for the TextMate tests, and the `tree-sitter` CLI
for the Tree-sitter ones (`CC` names the C compiler it uses). What is missing is skipped, with a line that says so, save that
in CI (`CI` set) nothing but `jq` may be.

For full Tree-sitter testing alone, run `tree-sitter generate && tree-sitter test` inside the directory of each grammar.

`goodbql-tree-sitter/test/highlight/schema.goql` is also a schema that the tests of the compiler and of the providers build.
It has to be valid, and what it declares goes in `tests/Goodb.Language.Tests/Replay/Schemas/highlight.goml` too. Run
`Goodb.Language.Tests` and `Goodb.Providers.ConformanceTests` after a change to it.

### TextMate grammars

In `goodbql-textmate/test/`, after `npm ci`:

- `node scopes.mjs` — the scope of a word, asserted in a comment under its line, as Tree-sitter's highlight tests do
  (`^` for the column of the caret, `<-` for that of the comment mark). The files are `<name>.<goql|goml>.scopes`. Those
  that read the text of a highlight test of Tree-sitter are listed in `sharedTexts` of `scopes.mjs`, which holds them to
  it: add a new one there.
- `node parity.mjs` — compares, for every word of every `.goql` and `.goml` of the repository, what the TextMate grammar
  and the Tree-sitter grammar take it for. It needs the `tree-sitter` CLI. A difference that is left is listed, with its
  reason, in `differences.txt`.

The two kinds of grammar differ in how they are finer, and the comparison takes these as agreeing: a parameter and a `let`
have a scope each in TextMate and are both `variable.special` to the queries, and the name of a group is a namespace to the
one and a property to the other.
