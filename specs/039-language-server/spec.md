# Feature 039 – Language Server

## What it does

`goodb-language-server` (`src/Goodb.LanguageServer`) speaks LSP over its standard streams and shows, while a file is
written, the diagnostics that the build would report: of the schema and the units of each project with an open file, of
its migrations and of their lock. It also answers, for `.goql` files, the semantic tokens, which color each name by what
it is, where a name is declared, and what there is to show of it, and it completes what is being written. It finds
where a name is named, in the project and in the file, and lists what a file declares. It does nothing else yet.

It is a native AOT executable, and the .NET tool `Goodb.LanguageServer` (one package for each platform, and `any` for
the rest). It uses `Goodb.Language` and neither Roslyn nor MSBuild: `ProjectCheck.Run` for schema and units,
`MigrationCheck.Run` for migrations. What each name is comes from the same call: `ProjectCheck.Run` fills a `NameIndex`
for what asks, from the parsers and from what already resolves the names, and the build, which does not ask, fills none.
No rule is written in the server; its only diagnostic of its own is
`analysis-failed`: the library is asked about all the files of a project at once, so when it throws, each of them is
given it, the schema and units or the migrations, whichever call it was.

## Which files are a project

A file belongs to the nearest folder above it with a `.csproj` whose build takes it; of several project files in one
folder the first by name counts, and the log says which. What the build takes is what the
SDK and `Goodb.SourceGeneration.targets` take by default: every `.goql`, and the migrations and lock of `migrations/`,
but nothing below the topmost `bin` and `obj`, below a folder whose name starts with a dot, or, in the web SDKs, below
`node_modules`, `jspm_packages` and `bower_components`. `RootNamespace`, `GoodbNamingConvention`,
`GoodbAccessibility` (060) and `GoodbMigrationChecks` are read from the project file and the nearest `Directory.Build.props`. The package and project
references are read there too, and in the nearest `Directory.Build.targets`, of which nothing else is (059). A `.goql`, or any other
document opened as one, of no project is judged alone; a migration or a lock of none is not judged. A project stays
loaded, and its problems shown, after its last document is closed; it goes with its project file.
`tests/Goodb.LanguageServer.Tests/Storage/BuildFilesTests` holds the choice of files against MSBuild.

A project that sets `EnableDefaultGoodbItems` to `false` (or `EnableDefaultItems`, when the first is not set) lists its
files, which is not read: the project is not judged, its open documents are answered with no diagnostic, and the log
says why.

Not read: MSBuild conditions (a property in a conditional group is left out), imports, properties of a
`Directory.Build.targets`, a `DefaultItemExcludes` of the
project, files listed as `AdditionalFiles` and `Link`s, and what changes the severity of a diagnostic or silences it
(`NoWarn`, `TreatWarningsAsErrors`, `.editorconfig`), and the references that another project or package brings
(`ORM494`, 059). In such a project the server may say something else than the
build. At most 20,000 folders of a project are read. The rules are those of the version of the server, which it does not
compare with the version of `Goodb.SourceGeneration` in the project: keep both the same.

## What is read again

- A file that the client tells of, by itself; the settings of a project when its project file or a shared file above it
  says another thing; the whole project when a folder of it came or went. What the build passes over reads nothing.
- A project that is not below a folder that the client has open (`workspaceFolders`, or `rootUri`) is asked for with
  patterns relative to its folder, and to those of its `Directory.Build.props` and `Directory.Build.targets`, when the
  client takes them; otherwise it is read again when a document is opened or closed. One of the two that appears outside of what is watched
  is seen at the next open or close.
- A folder that is there and cannot be listed keeps the files that were known of it.
- A failure of the server over one project stops no other: its open documents say `analysis-failed`, and the next
  diagnosis loads it again.

## Requests

The result of a diagnosis is the snapshot that every request reads. A request is a type of its own
(`ILanguageRequest`), which announces its capability and answers it; the session knows none of them.

- An answer is of the current text: a request waits until the last state is analyzed, and is refused
  (`ContentModified`) when its document changes before.
- `$/cancelRequest` and `shutdown` refuse what still waits.

## Semantic tokens

`textDocument/semanticTokens/full`, for `.goql` files; migrations have none yet. Tokens are in order and do not overlap.

- Names are recorded for every file of a project, for a reference may be in any; what only a hover shows of a
  declaration, the signature of a unit above all, is recorded for the open documents alone. Measured on macOS
  (`arm64`, Release, JIT) over 79 files of the conformance tests, recording every name took the edit from
  about 780 ms to about 810 ms; in native AOT (`linux-x64`) over 101 files, `references` measured 7–9 ms,
  `documentHighlight` 0.3–1.3 ms and `documentSymbol` 1.6–24 ms (all within the 50 ms limit), while a full edit
  measured ~900–1080 ms (already above the 100 ms limit before this slice).
- A name that is not resolved has no token, and keeps the color the editor gave it.
- The words `Set`, `List`, `Bag` and `Map` have none: the highlighting has no style of their own for them. Nor has
  what stands before a `::`, a module or a database, which the highlighting already tells apart.
- The server asks `workspace/semanticTokens/refresh`, of a client that offers it, when an analysis changes the tokens of
  an open document that was asked about, as when another file changes what a name means.
- In Zed the tokens have the styles of the tree-sitter queries (`semantic_token_rules.json`), and the user turns them on
  with `"semantic_tokens": "combined"`. `tooling/docs/editor-integration.md` has the table.

## Definition and hover

`textDocument/definition` and `textDocument/hover`, for `.goql` files; migrations have neither yet. Both read the same
index of names as the tokens: the name at the position, or else the one that ends there.

- A definition is where the declared name stands, in the same file or another of the project, open or not. A name that
  no file declares (a value type, a function of a library, an annotation, a word of a collection) or that was not
  resolved answers `null`. No unit is used by another in the language, so a unit is only its own declaration.
- A hover shows the declaration as it is written, what it is, the comments directly above it, and for a parameter, a
  `let`, a `with` and the alias of a row its type; for a query or mutation its method in C#; for a member its columns.
  What the parsers say the text of is shown whole, a unit up to its parameters; a lambda parameter and a member of a
  result are shown by what they are alone.
- The column of a member is the one of the tables that the DDL creates. A member of a trait or of an abstract entity has
  one in each table that holds it. A collection of entities has none of its own: the hover names the column of its
  elements that points back.
- A reference to a composite key has several columns (040), those that it shares with its owner among them; the hover
  names them all for their table. So does the hover of the collection that it is the other side of.
- The signature comes from the code that the generator writes it with (`UnitSignature`). A unit with an error has none.
- The text of a declaration is read again from its file when it is asked for, so a check keeps nothing of the files
  that are not open.
- A hover is markdown for a client that offers it in `textDocument.hover.contentFormat`, and else plain text. What a
  file wrote is never read as markdown.
- Over a file with a syntax error, both answer for what was read.

## References, highlights and symbols

`textDocument/references`, `textDocument/documentHighlight` and `textDocument/documentSymbol`, for `.goql` files;
migrations have none yet.

- **References** are the names of the index that mean the same as the one at the position: those that have its
  declaration, over every `.goql` of the project, open or not, with the declaration when the client asks for it. A module
  is declared by each of its files, so it is known by its name. A member of a trait or of an abstract entity has the uses
  of every entity that takes it. A name that no file declares (a value type, a function of a library, an annotation, a
  method, a word of a collection, the type after `into`) has none.
- A name that nothing resolved is not found, as when its unit has a diagnostic that kept it from being planned.
  Neither are the names inside the SQL of a `@check(…, language: "sql")` or of a `sql` block, nor those of migrations.
- **Highlights** are the references within the document. A value (a parameter, a `let`, a `with`, the alias of a row,
  a lambda parameter) is *written* where it is declared, and a member where an `insert` or a `set` assigns it; their
  other uses are *read*. Everything else is *text*.
- **Symbols** nest: a module, entities and traits with their members, scalars, aliases, functions of the database, and
  groups with their units. A module holds nothing, for it is declared by a line. Session values and extensions are not
  listed. A file with a syntax error lists what was read. The list is nested (`DocumentSymbol`) whatever the client says.
- The symbols are read from the document alone, when they are asked for.

## Completion

`textDocument/completion`, for `.goql` files; migrations have none yet. Trigger characters: `.`, `@` and `:`.

| Where the cursor stands | What is offered |
|---|---|
| start of a file or between declarations | the declarations that may stand there, `postgres::extension` among them |
| the type of a member, a parameter, a function; inside `Set<…>`, `Map<…>` | value types, scalars, aliases, entities and collections, those alone that are allowed there |
| after `postgres::` in a schema | `extension` |
| in the parentheses of a reference that shares members of its owner | before the `:`, the members of the target that may be shared; after it, the members of the owner that may hold them |
| after `extending` | traits and abstract entities, or the types that a `scalar` may extend |
| after `@`, `postgres::`, `sqlite::` | the annotations that are allowed on what they annotate, without those it already has |
| after `in`, `join a in`, `insert`, `update`, `delete` | entities, and in a query in parentheses the collections of the rows in scope |
| after `u.`, `u.owner.`, `r?.` | the members of that type; on a value or a collection, its methods and aggregates |
| where an expression begins | the rows, parameters, `let` and `with` names in scope, and the functions |
| in `tags.Contains(…)` and `scores.ContainsKey(…)` of a collection of values (037) | the same, without the parameters, functions and session values of a type that it cannot hold |
| where a clause may begin | the clauses that may follow those that are written |
| in the shape of a `select` or a `returning` | the members not yet chosen |
| after a shape or a composition that is selected, and after a nested object of a shape | `into`; in a query in parentheses only where a member holds it (`name = (…)`) |
| in the body of an `insert` or a `set` | the members not yet assigned, the required ones first; none that the database or Goodb fills |
| the type of a session value (041) | the value types that it can hold, and the scalars and aliases of them |
| where a unit or a policy takes a value, and after `session::` there | the session values of the module; none in `@check` |
| in the parentheses of `@default` (041, 066, 072), and after `session::` or `module.` there | the session values of the module, the functions of every module and `std::now` whose type fits the member, by the rule of the build; all of them where the type of the member is not known |
| after `@` (041, 044) | `postgres::policy` beside `policy`, and `postgres::column_type`, `postgres::check` and `sqlite::check`, which are only written with their database |
| the parentheses of a collection of values (047) | `from:` and `value:`, then the options that the read takes; after them the entity, and the members that may be the value or the key |
| the shape of an item of a map, and after `?.` on it (047) | the members of the item |
| the type of a parameter or of the values of a list (045) | also the scalars of the module |
| where a member that may have no value is assigned with `=` (052) | also `null` |
| where a query takes a row lock, and inside of one (059) | `for update` and the other strengths, then `of` and the rows that surely exist, `skip locked` and `nowait`; none in a query in parentheses, with a `skip` or an aggregate, over a page, or in a project of SQLite alone, as far as what stands before the cursor says |
| the arguments of a `check` (061) | in the condition, the members; after it, those of `name:` and `language:` that are not written |
| after the type of a parameter or of the result of a `function` (062) | `postgres::column_type` |
| in a comment or a string | nothing |

- **The parser says what it expects.** The word being written (or the empty place) becomes one token of its own, and the
  parser that reaches it records what it would have taken there and what the unit has declared until then. No text is
  read by hand, and there is no second grammar. A build never has such a token, so nothing of what it does or says
  changes. What a list holds (annotations, value types, clauses, methods) is read from the table that the parser and the
  validator read.
- **What is read.** The text of the document as it is now is parsed; the rest of the project is taken from the last
  analysis, and so is a declaration of the same file that the half-written text loses. A request is answered without
  waiting for the diagnosis of the last edit, on a thread of its own; only a document that has not been analyzed yet waits
  for its first analysis. An answer is dropped (`ContentModified`) when its document changes before it is sent.
- **An item** has its kind, its type or signature in `detail`, the comment above its declaration as plain text
  documentation, a `sortText` that puts what is likely first, and a `textEdit` over the whole word that is written, so
  that the end of a word is replaced and never doubled. After `insert Entity x`, a body with every required member is
  offered: with stops to a client that takes snippets, as plain text to another. `isIncomplete` is false, and nothing is
  cut.
- **What no file declares is not offered.** The type after `into` is of C#, and the name of an extension is the
  database's.
- **The rules of the language hold.** A member of a key is not typed by an entity that leads back to it through keys, and
  a shared part is one that the rules of the tables take. A member is typed by an entity of any file (049), one that has a key; a
  parameter by an entity with a composite key alone. A constraint is offered on the types that it applies to. A reference
  in a shape comes with its key (`buyer: { id }`) unless what is taken of it is written. After `from`, the result of a
  query is a name or a projection, so no function is offered there. Scalars, traits and abstract entities offered to a member
  are those of its file, and functions of other modules are written `module.name` (049).
- **What is offered is accepted**: put in the place of the cursor, an item brings no error about its own name. What is
  still to be written may: the arguments of a function or an annotation, the types of a collection.

## Transport

The server keeps its own reading and writing of messages. `StreamJsonRpc` 2.26.154 was measured on `linux-arm64`: it
took the executable from 7.6 MB to 10.6 MB, over the limit below, raised the median of `initialize` from 3.6 ms to
4.9 ms, and its JSON formatter raises trimming and AOT warnings (IL2026, IL3050) that could only be suppressed.

## Threads, and what each owns

| Thread | Owns |
|---|---|
| Messages | Reads the input and fills the queue; it touches nothing else. |
| Main (session) | The protocol: lifecycle, the open documents and their texts, what changed on the disk. It hands immutable states to the diagnosis. |
| Diagnosis | The projects, what is kept between two states, the disk, and what was told to the client. 16 MB of stack, for the parsers go down with the nesting of a text. |
| Typed text | What a completion keeps between two answers. It answers while a diagnosis runs; 16 MB of stack, for it reads the same texts. |

The writer of messages is shared, and locks. The typed text thread reads two things that another thread writes, each an
immutable value behind a volatile field: the last analysis that ended, of the diagnosis, and the open documents as they
are now, of the session.

## Invariants

- **Never less than the build**, in the projects whose settings it reads (above). The server says every diagnostic of
  the generator, with the same code, message and place. It says more only where the generator writes a file as a whole
  and stays silent: the units of a file with a syntax error, and of a file where a unit reaches an entity that lacks
  members. `tests/Goodb.SourceGeneration.Tests/Agreement` holds this over the schemas of the repository, broken with a
  fixed seed. Places differ only where the protocol cannot say them: past the end of a file, and inside a surrogate
  pair.
- **The library orders the rules.** Each diagnosis calls it with all the texts of the project.
- **The last state wins.** A newer one cancels the diagnosis that runs, and nothing older is published after it. One
  that follows a cancelled one is left to end, or one who types faster than a diagnosis takes would get no answer.
- **What is kept changes nothing.** Of the projects it has loaded, the server says what one that was just started, and
  opened the same projects, would say.
- Positions are UTF-16, or UTF-8 when the client offers it.
- The extension of the migration files comes from `MigrationFileName.Extension`.

## Limits

On the native executable. `tooling/language-server/measure.py` measures them and fails on one that is exceeded; it is
run by hand, on a machine at rest.

| What | Limit |
|---|---|
| `initialize`, the executable started directly | 50 ms |
| An edit until its problem, project of the conformance tests | 100 ms |
| A definition or a hover, after the edit before it is diagnosed, same project | 20 ms |
| References, highlights or symbols, after the edit before them is diagnosed, same project | 50 ms |
| A completion right after an edit, project of the conformance tests, 95th percentile | 30 ms |
| The executable | 10 MB |

## Slices, in the order they are done

1. Diagnostics (done).
2. Semantic tokens (done, for `.goql` files).
3. Go to definition and hover (done, for `.goql` files).
4. Completion (done, for `.goql` files).
5. Find references, document highlight and document symbols (done, for `.goql` files).

Still to do, in this order:

6. Migrations.
7. The symbols of the project (`workspace/symbol`).
8. Rename.
9. Format.
10. Code actions.

Also open: releases of the executable for each platform, which the Zed extension could then download.
