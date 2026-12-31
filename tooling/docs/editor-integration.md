# GoodbQL Editor Integration Guide

This document explains how to get good syntax highlighting for GoodbQL (`.goql` files) and its migrations (`.goml` files)
in various editors and environments.

> **Current Status (2026)**: Zed is the editor we support first, as a development extension. The TextMate grammars are kept and
> tested for editors that read them; Orca has a plugin with them. GitHub and other repository viewers have best-effort support.

## Zed

1. In Zed, open the Command Palette and run **Extensions: Install Dev Extension**.
2. Select the folder `tooling/zed-goodbql/` from the Goodb repository.

The extension provides syntax highlighting powered by the shared Tree-sitter grammar, along with bracket matching and basic structure support.
It also starts the language server, which shows the diagnostics of the build while a file is written:
[how to turn it on](../../docs/guides/language-server-zed.md).

Zed builds the grammars from the commits that `tooling/zed-goodbql/extension.toml` names. For SQL highlighting inside the
`sql` blocks of a migration, install Zed's **SQL** extension as well.

## Orca

The plugin in `tooling/orca-goodbql` colors `.goql` and `.goml` files: [how to install it](../orca-goodbql/README.md).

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
| Field: declared member, member after a dot, field of a shape, target of an assignment, name of an option or of an annotation's argument, name in a `@check` | `variable.other.property` |
| Parameter: its declaration, and a name alone in an expression, or one that a method or `Length` is read of (a parameter, or a `let` or `with` used there) | `variable.parameter` |
| Local variable of `let` and `with`, where declared | `variable.other.constant` |
| Alias of a row, module name | `variable.other` |
| Unit (`query`, `mutation`) and function of another module (`billing.net(…)`) | `entity.name.function` |
| Functions of the language (`now()`, `lower(…)`, `std.lower(…)`) and aggregate functions (`count(…)`, `any(…)`, `all(…)`, `sum(…)`, `average(…)`, `min(…)`, `max(…)`) | `support.function.builtin` |
| Group | `entity.name.namespace` |
| Annotation: `@` and its name | `punctuation.definition.annotation`, `entity.name.function.decorator` |
| `true`, `false` | `constant.language.boolean` |
| Number, text, comment | `constant.numeric`, `string.quoted.double`, `comment.line` and `comment.block` |
| `postgres`, `sqlite` before `::sql` or in `@database::name` | `support.constant.dialect` |
| Embedded SQL, between the braces of a `sql` block | `meta.embedded.block.sql`, with the SQL grammar's own scopes; a block of one database adds `meta.dialect.postgres` or `meta.dialect.sqlite` |

A TextMate grammar reads by syntax, one line at a time. A name alone in an expression is `variable.parameter` whether it
names a parameter or a `let`: only a language server can tell. What is cut between lines may be read wrong, for example:

- a declaration cut between its word and its name, such as `entity` or `insert` alone on a line;
- `from u` with `in User` on the next line;
- in a shape or an assignment block, a bare name on the line after the operator or the `:` of a choice that takes it,
  which is read as a field;
- a parameter on the line after `when a &&`, or after the `:` of a choice;
- `rename module sales` with `to commerce` on the next line.

## Colors: the captures of the Tree-sitter queries

Zed reads `highlights.scm`. The names of values (parameters, `let` and `with`) are `variable.special` there: the One themes
that come with Zed give `variable.parameter` the red of `property`, so a parameter would look like a field. Aliases of rows
are `variable`. Zed takes the closest name that a theme has, so in a theme with `variable` and without `variable.special` a
parameter looks like an alias; `variable.parameter` is used only where a theme has neither.

The queries read by syntax too, and are wrong or vague about:

- a parameter and a `let`, which look the same in an expression;
- a `let` that is selected whole or, being a row, has a member read (`select score`, `owner.name`), which looks like an
  alias there and like a value where it is declared;
- a `let` written alone as a member of a select list, which looks like a member;
- the alias of a row written alone (`where p is null`), which looks like a value;
- a row with a member called `Length`, which looks like a value in `b.Length`;
- a member in a `@check` under more than eight operators, `&&` and `||` included, which looks like a value.

## Colors: the semantic tokens of the language server

The server settles these in `.goql` files, from what the library says each name is. Zed applies its tokens when
`semantic_tokens` of the language is `combined` ([how to turn it on](../../docs/guides/language-server-zed.md#4-turn-on-the-colors-of-the-server)):
over the captures, so what has no token keeps theirs. The extension's `semantic_token_rules.json` gives each token the
style of the capture, so that only what the queries have wrong changes color. A name that is not resolved, the words
`Set`, `List`, `Bag` and `Map`, the module or the database before a `::`, and the migrations have no tokens.

| Name | Token | Style |
| --- | --- | --- |
| Module where it is declared | `namespace` | `variable` |
| Entity, trait, custom scalar, alias, record of `into` | `type` | `type` |
| Built-in type | `type.defaultLibrary` | `type.builtin` |
| Parameter | `parameter` | `variable.special` |
| `let`, `with`, parameter of a lambda over values where used | `variable.readonly` | `variable.special` |
| Alias of a row, parameter of a lambda over rows, declaration of any lambda parameter | `variable` | `variable` |
| Member, field of a result, group, name of an argument or of an option | `property` | `property` |
| Unit, function of the database | `function` | `function` |
| Functions of the language and aggregate functions | `function.defaultLibrary` | `function.builtin` |
| Method | `method` | `function` |
| Annotation | `decorator` | `attribute` |

`tests/Goodb.LanguageServer.Tests/Highlighting` compares the two over every `.goql` of the repository, and
`differences.txt` there says where they differ and why. It reads the rules and the queries, not a screen: how a theme
shows them was not checked by it.

## Repository Viewers (GitHub, GitLab, etc.)

### Current Best-Effort Support

Because GoodbQL is a custom language, full first-class syntax highlighting on public GitHub requires a contribution to [github-linguist/linguist](https://github.com/github-linguist/linguist). Until that happens, you can get reasonable results using language mapping.

Add this to your repository's `.gitattributes`:

```gitattributes
*.goql linguist-language=TypeScript
*.goml linguist-language=TypeScript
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
- There is no VS Code extension for now.
- Zed support currently requires installing as a development extension.
- GitHub highlighting is best-effort via language mapping. First-class support requires contributing the Tree-sitter grammar to Linguist (tracked in `tooling/grammar/CONTRIBUTING.md`).

Feedback and contributions to improve the grammars and extensions are very welcome.