# Language Server And Grammars

## Language server

- It has no rule of its own. The diagnostics are those of `ProjectCheck.Run` and `MigrationCheck.Run`
  ([039](../specs/039-language-server/spec.md)), so an error that only the editor shows, or only the build, is a mistake
  in `src/Goodb.Language`.
- It may say more than the build while a file is half written, and never less. `LanguageServerAgreementTests` and
  `HalfWrittenTests` hold it.
- A look ahead that only a completion needs is its own, and runs only where there is a cursor. The end of a unit that lacks a
  bracket is a guess, and one that the build shares refuses a unit that has a word such as `query` for a name.
- It runs no MSBuild. It reads the project files by itself (`ProjectBuild`), and so knows only the properties that it
  was taught.
- Names are recorded for every file at each diagnosis, and descriptions only for the files that are open, for the memory
  and the time that a large project takes. `tooling/language-server/measure.py` measures it.

## Grammars

- The syntax is described three times: the parser, Tree-sitter (`tooling/grammar/goodbql-tree-sitter`,
  `tooling/grammar/goml-tree-sitter`) and TextMate (`tooling/grammar/goodbql-textmate`). A change of syntax is a change
  of the three. The steps are in [the grammar guide](../tooling/grammar/CONTRIBUTING.md), and
  `tooling/grammar/validate-grammar.sh` checks them.
- The Orca plugin (`tooling/orca-goodbql`) holds copies of the two TextMate grammars, so a change of syntax changes them
  too, and the script compares them. Its version, the `version` of its manifest, is its own: raise it with what it holds.
- A migration file has whole queries, those of its views (099). `view-clauses` and `view-fields` of
  `tooling/grammar/goodbql-textmate/goml.tmLanguage.json` repeat `clauses` and `fields` of
  `tooling/grammar/goodbql-textmate/goodbql.tmLanguage.json`, and the queries of highlighting of
  both Tree-sitter grammars repeat each other too: a new word of a query is written in both.
- The generated parsers are committed. Generate them with the version of the tool that wrote them, which is
  `TREE_SITTER_VERSION` in `.github/workflows/ci.yml`: another one writes other files.
- Where the server and the grammar colour a word differently, the difference is a line of
  `tests/Goodb.LanguageServer.Tests/Highlighting/differences.txt`.
- Zed fetches the grammar from a commit that is already pushed (`tooling/zed-goodbql/extension.toml`). The commit that
  moves that pin is the last of a branch, after its last rebase: a rebase gives the grammar another commit.
