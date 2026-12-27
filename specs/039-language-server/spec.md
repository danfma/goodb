# Feature 039 – Language Server

## What it does

`goodb-language-server` (`src/Goodb.LanguageServer`) speaks LSP over its standard streams and shows, while a file is
written, the diagnostics that the build would report: of the schema and the units of each project with an open file, of
its migrations and of their lock. It also answers, for `.goql` files, the semantic tokens, which color each name by what
it is, where a name is declared, and what there is to show of it. It does nothing else yet.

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
`node_modules`, `jspm_packages` and `bower_components`. `RootNamespace`, `GoodbNamingConvention` and
`GoodbMigrationChecks` are read from the project file and the nearest `Directory.Build.props`. The package and project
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

- Names are recorded for the open documents alone. Recording those of every file of a project took the edit of the
  conformance tests, of 52 files, from 92 ms to 127 ms, over the limit below.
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

The writer of messages is shared, and locks.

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
| The executable | 10 MB |

## Slices that follow, in this order

1. Diagnostics (done).
2. The symbols of the project.
3. Go to definition and hover (done, for `.goql` files).
4. Semantic tokens (done, for `.goql` files).
5. Migrations.
6. Find references.
7. Completion.
8. Rename.
9. Format.
10. Code actions.
11. Document symbols.

Also open: releases of the executable for each platform, which the Zed extension could then download.
