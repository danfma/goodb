# GoodbQL Editor Integration Guide

This document explains how to get good syntax highlighting for GoodbQL (`.goql` files) and its migrations (`.goqm` files)
in various editors and environments.

> **Current Status (2026)**: Best experience is available in VS Code. Zed support is available via dev extension. GitHub and other repository viewers have best-effort support.

## Visual Studio Code (Recommended)

Install the official **GoodbQL** extension from the VS Code Marketplace.

The extension activates automatically for `.goql` and `.goqm` files and provides:
- Syntax highlighting
- Bracket matching
- Comment toggling
- Basic auto-closing pairs
- In migrations, SQL highlighting inside `sql` blocks (see the extension's README for where it is approximate)

No manual configuration is required.

## Zed

1. In Zed, open the Command Palette and run **Extensions: Install Dev Extension**.
2. Select the folder `tooling/zed-goodbql/` from the Goodb repository.

The extension provides syntax highlighting powered by the shared Tree-sitter grammar, along with bracket matching and basic structure support.

Zed builds the grammars from the commits that `tooling/zed-goodbql/extension.toml` names. For SQL highlighting inside the
`sql` blocks of a migration, install Zed's **SQL** extension as well.

## Colors: the scopes of the TextMate grammars

What an editor that reads the TextMate grammars (`tooling/grammar/goodbql-textmate/`) gets for each thing, to color it or
to check a theme against. Each scope ends in `.goodbql`, which the table leaves out, except those of embedded SQL. The files in
[`tooling/grammar/examples/`](../grammar/examples/) show most of the language.

| Thing | Scope |
| --- | --- |
| Keyword (`entity`, `query`, `from`, `where`, `select`, `create`, `rename`, …) | `keyword.control` |
| Operator (`==`, `&&`, `=`, `?`, …) | `keyword.operator` |
| `like` | `keyword.operator.word` |
| Entity, trait, custom scalar and alias, where declared and where used; the record of `into` | `entity.name.type` |
| Built-in type (`String`, `Int`, `Uuid`, …) | `storage.type` |
| Field: declared member, member after a dot, field of a shape, target of an assignment, name of an option or of an annotation's argument | `variable.other.property` |
| Parameter: its declaration; its name after `skip`, `take`, `when` and `in`, and before `=>` | `variable.parameter` |
| Local variable of `let`, where declared | `variable.other.constant` |
| Alias of a row, `with` binding, module name, and a name alone in an expression (a parameter or a `let` used there) | `variable.other` |
| Unit (`query`, `mutation`) and method (`.Contains(…)`, `.Sum(…)`) | `entity.name.function` |
| `std::now` | `support.function.builtin` |
| Group | `entity.name.namespace` |
| Annotation: `@` and its name | `punctuation.definition.annotation`, `entity.name.function.decorator` |
| `true`, `false` | `constant.language.boolean` |
| Number, text, comment | `constant.numeric`, `string.quoted.double`, `comment.line` and `comment.block` |
| `postgres`, `sqlite` of a `sql` block | `support.constant.dialect` |
| Embedded SQL, between the braces of a `sql` block | `meta.embedded.block.sql`, with the SQL grammar's own scopes |

A TextMate grammar reads by syntax, one line at a time. A name alone in an expression is `variable.other` whether it names
a parameter or a `let`: only a language server can tell. What is cut between lines may be read wrong, for example:

- a declaration cut between its word and its name, such as `entity` or `insert` alone on a line;
- `from u` with `in User` on the next line;
- in a shape or an assignment block, a bare name on the line after the operator or the `:` of a choice that takes it,
  which is read as a field;
- a parameter on the line after `when a &&`;
- `rename module sales` with `to commerce` on the next line.

## Repository Viewers (GitHub, GitLab, etc.)

### Current Best-Effort Support

Because GoodbQL is a custom language, full first-class syntax highlighting on public GitHub requires a contribution to [github-linguist/linguist](https://github.com/github-linguist/linguist). Until that happens, you can get reasonable results using language mapping.

Add this to your repository's `.gitattributes`:

```gitattributes
*.goql linguist-language=TypeScript
*.goqm linguist-language=TypeScript
```

**Tips for better results:**
- TypeScript usually gives decent keyword/string/comment coloring for GoodbQL.
- You can try other languages (e.g., `Rust`, `Go`, or `JSON`) if they match your style better.
- This only affects language detection and highlighting — it does **not** give you GoodbQL-specific tokens.

### Future First-Class Support

We maintain a proper Tree-sitter grammar (the recommended path for GitHub in 2026). Once we contribute it to Linguist, GoodbQL files will get accurate, native highlighting on GitHub without any `.gitattributes` workaround.

See `tooling/grammar/` for the current grammar and contribution notes.

### GitLab / Other Platforms

Most platforms that support TextMate or Tree-sitter grammars can use the artifacts in `tooling/grammar/`. Check the platform’s documentation for custom language support.

## Other Editors

The grammar artifacts live in `tooling/grammar/`. They can be used in:
- Any editor that supports TextMate grammars
- Editors with good Tree-sitter support (by referencing the grammar repository)

Detailed instructions will be added as support expands.

## Contributing

See the main project documentation for how changes to the GoodbQL language should be reflected in the grammar and extensions.

## Known Limitations & Future Work (as of first release)

- The grammars are functional for the core GoodbQL constructs but are not yet exhaustive (some newer or edge-case syntax may have incomplete highlighting).
- VS Code extension is distributed as a local `.vsix` or development extension. A Marketplace release is planned.
- Zed support currently requires installing as a development extension.
- GitHub highlighting is best-effort via language mapping. First-class support requires contributing the Tree-sitter grammar to Linguist (tracked in `tooling/grammar/CONTRIBUTING.md`).

Feedback and contributions to improve the grammars and extensions are very welcome.