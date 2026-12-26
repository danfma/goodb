# Contributing to the GoodbQL Grammar

This directory contains the canonical grammars for GoodbQL.

## Structure

- `goodbql-tree-sitter/` — Primary grammar (Tree-sitter) of `.goql` files
- `goodbql-migration-tree-sitter/` — That of migrations (`.goqm`). It extends the grammar of `.goql`, so that members,
  types, annotations and expressions are written once, and the words of migrations are no keywords in a schema
- `goodbql-textmate/` — Secondary grammars (TextMate), for editors that read them and as a GitHub fallback
- `examples/` — A few short files that show most of the language. Tests of `Goodb.Language` and of the generator read them
- `fixtures/` — Sources that the validation parses

## Migrations

The grammar follows the parser of the compiler (`MigrationParser`), which is what decides.

The end of a `sql` block is found by `goodbql-migration-tree-sitter/src/scanner.c`, which is the compiler's `SqlReading`
written in C: **a change in the one is a change in the other**. Where a body ends is listed once, in
`tests/Goodb.Language.Tests/Migrations/sql-block-cases.json`: `validate-grammar.sh` makes
`test/corpus/sql_block_cases.txt` from it (with `jq`), so a case is added to the list and never to that file. The tests
of the compiler's scanner read the same list. What is in front of a block, and the comments around it, are in
`test/corpus/sql_blocks.txt`. A block for both databases that they would end at different places is read to the
later end, as the compiler does; it says `ORM238` there, and the editor says nothing.

What stands between `sql` and the `{` follows the compiler's `SqlBlockHeader`: `sql postgres {` and `sql(postgres {` are
read without an error, so that their body is still read as SQL, and the compiler reports the missing parenthesis.

Where the `;` before a `sql` block is missing, the tree-sitter grammar goes on without an error, so that the body is
still read as SQL. The compiler reports it. A block written where no statement can stand, as inside the braces of an
entity, or one that names an unknown database after a missing `;`, is an error here, and its body may be read as GoodbQL.

## When to Update the Grammar

Update the grammar whenever new syntax is added to GoodbQL (new keywords, constructs, expression forms, etc.).

The Tree-sitter grammar is considered the source of truth for new features.

## Process for Language Changes

1. Add support in the Tree-sitter grammar first (`grammar.js` + relevant `.scm` queries).
2. Port the equivalent support to the TextMate grammar.
3. Update the tests and `examples/`: the highlight tests of Tree-sitter, and the `.scopes` files of the TextMate
   grammars. A table that changes in `examples/schema.goql` changes in `examples/migrations/` and in
   `tests/Goodb.Language.Tests/Replay/Schemas/examples.goqm` as well.
4. Update the Zed extension if needed.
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
It has to be valid, and what it declares goes in `tests/Goodb.Language.Tests/Replay/Schemas/highlight.goqm` too. Run
`Goodb.Language.Tests` and `Goodb.Providers.ConformanceTests` after a change to it.

### TextMate grammars

In `goodbql-textmate/test/`, after `npm ci`:

- `node scopes.mjs` — the scope of a word, asserted in a comment under its line, as Tree-sitter's highlight tests do
  (`^` for the column of the caret, `<-` for that of the comment mark). The files are `<name>.<goql|goqm>.scopes`. Those
  that read the text of a highlight test of Tree-sitter are listed in `sharedTexts` of `scopes.mjs`, which holds them to
  it: add a new one there.
- `node parity.mjs` — compares, for every word of every `.goql` and `.goqm` of the repository, what the TextMate grammar
  and the Tree-sitter grammar take it for. It needs the `tree-sitter` CLI. A difference that is left is listed, with its
  reason, in `differences.txt`.

The two kinds of grammar differ in how they are finer, and the comparison takes these as agreeing: a parameter and a `let`
have a scope each in TextMate and are both `variable.special` to the queries, and the name of a group is a namespace to the
one and a property to the other.
