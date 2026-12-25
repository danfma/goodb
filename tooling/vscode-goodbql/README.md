# GoodbQL for Visual Studio Code

Syntax highlighting and basic language support for GoodbQL (`.goql` files).

## Features

- Syntax highlighting for GoodbQL schema (`.goql`) and query/mutation (`.goql`) files
- Bracket matching and auto-closing
- Comment toggling
- Automatic activation — no configuration required

## Installation

1. Install the **GoodbQL** extension from the VS Code Marketplace.
2. Open any `.goql` or `.goql` file — highlighting works immediately.

## Development

To work on the extension locally:

1. Clone the Goodb repository
2. Open the `tooling/vscode-goodbql/` folder in VS Code
3. Run the "Extension: Debug" command (F5) to launch an Extension Development Host
4. Open a `.goql` or `.goql` file to test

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