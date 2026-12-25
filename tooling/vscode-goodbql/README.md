# GoodbQL for Visual Studio Code

Syntax highlighting and basic language support for GoodbQL (`.goql` files) and its migrations (`.goqm` files).

## Features

- Syntax highlighting for GoodbQL schemas, queries and mutations (`.goql`)
- Bracket matching and auto-closing
- Comment toggling
- Automatic activation — no configuration required
- Migrations (`.goqm`): their statements, annotations and types, and the body of `sql`, `sql(postgres)` and
  `sql(sqlite)` blocks highlighted as SQL

## Where the highlighting of a migration is approximate

The highlighting is a TextMate grammar, which reads one line at a time; the compiler is what decides where a `sql` block
ends and what a file means.

- A string `E'…'` that goes on in a further line (`E'a'` and, below it, `'\'}'`) is read there by the rules of a string
  without escapes, so a `\'` in the further part can end the block too soon.
- A block that names no database, or both, is read by the rules of PostgreSQL. Where SQLite would end it elsewhere, the
  compiler refuses the block (`ORM238`), and what is highlighted may end it at another `}` than the compiler reports.
- `sql(sqlite)` is read as SQLite only when `sqlite` and the `)` or `{` after it are on the line of `sql`, with no comment
  before them.
- A name is told from a word of the language by what follows it on its line. An entity called `sql` whose name is on
  the line after `entity` is taken for a block.
- Words of data statements (`insert`, `update`, `delete`) are not highlighted: the migration language does not have
  them yet.

## Installation

1. Install the **GoodbQL** extension from the VS Code Marketplace.
2. Open any `.goql` or `.goqm` file — highlighting works immediately.

## Development

To work on the extension locally:

1. Clone the Goodb repository
2. Open the `tooling/vscode-goodbql/` folder in VS Code
3. Run the "Extension: Debug" command (F5) to launch an Extension Development Host
4. Open a `.goql` or `.goqm` file to test

## Grammar

The highlighting is powered by the shared GoodbQL grammar located at `tooling/grammar/`.

For information about the grammar format and how to contribute new syntax support, see the main project documentation.

## Roadmap

Future versions may include:
- Semantic tokens (via Language Server)
- Snippets
- Formatting
- Diagnostics

## License

[MIT](https://github.com/danfma/goodb/blob/main/LICENSE)