# Feature Specification: the rules of a unit in `Goodb.Language`

**Feature Branch**: `036-rules-in-library`

**Created**: 2026-12-25

**Status**: Draft

**Input**: "A language server for GoodbQL in Zed that shows every diagnostic of a query and of a mutation."

## Context

The server is a .NET Native AOT program without Roslyn. What it has to say about a schema is already in
`Goodb.Language`. The rules of a `query` and of a `mutation` were in `Goodb.SourceGeneration`, and only there, though none
of them needs Roslyn. This feature is the library's part: it moves those rules, and gives one entry that says
everything about the files of a project. The server, completion, hover, definition and rename are later features.

| | Library (`Goodb.Language`) | Generator (`Goodb.SourceGeneration`) |
| --- | --- | --- |
| Reads | text | `AdditionalFiles` |
| Judges | every rule of a schema and of a unit | nothing |
| Gives | diagnostics, and a plan for each unit that passed | C# for the plans |

## Requirements

### Where a rule is

- **FR-001**: A rule of a schema or of a unit is written once, in `Goodb.Language`. Neither the generator nor a server
  creates a diagnostic about a unit.
- **FR-002**: The rules do not know the emitters. They give diagnostics and a plan of neutral values: the SQL tree of each
  statement, what each parameter is bound to, and, for a shaped result, how it is made from the columns. A flat
  projection and a `returning` carry no such plan: the generator writes them from the unit and its entity, in the order
  of the columns of the statement. One thing of a plan is not yet neutral: the CLR type of what is read, which the model
  holds as its C# name. A generator writes a plan as C#.
- **FR-003**: What a statement binds is a value, not text of a language: a parameter of the unit and what is read of it,
  the result of an earlier binding, or a constant with its type (an instant included). Two values with the same content are
  equal, so that the uses of one value share one SQL parameter.

### The single entry

- **FR-004**: The entry takes the files of a project, each as a path and its text, and the settings that the build would
  give: the naming convention, and optionally the root namespace, the folder of the project and the `Link` of files from
  outside it. Folders are part of a namespace, so two names meet only where the build would have them meet.
- **FR-005**: It gives every diagnostic of the schema and of the units, the rules across files included, and for each file
  what is known of it: its module, its schema and its units, and the diagnostics located in it. A file given twice by two
  paths is read once, as the build reads it.
- **FR-005a**: A caller may give up: the token is looked at between files and between units.
- **FR-006**: It reads no disk. Migrations (`.goml`) and `migrations.lock` are not part of it: their rules are already in
  the library, behind `MigrationSet` and `MigrationReplay`.
- **FR-007**: A file with a syntax error still has judged every unit that the parser kept. Not generating code for such a
  file is a decision of the generator, and stays as it was: it reports the syntax errors of the file and nothing about its
  units. In the same way, the entry says nothing of a unit that reaches an entity that lacks members (035) and judges the
  others, where the generator, which writes one class for the queries of a file and one for its mutations, says nothing of
  any of them. For a project without either, the entry and the generator give the same diagnostics; with them, the entry
  gives at least those of the generator. For that, a rule of names that reports at one of several units takes those of
  whole files before those of broken ones, since the generator takes no name from a broken file.

The shape of the entry:

```csharp
CheckedProject ProjectCheck.Run(
    IReadOnlyList<ProjectFile> files,
    ProjectSettings settings,
    CancellationToken cancellationToken = default
)

record ProjectFile(string Path, string Text)
record CheckedProject(IReadOnlyList<CheckedFile> Files, IReadOnlyList<DiagnosticInfo> Diagnostics)
record CheckedFile(string Path, SchemaModel Schema, UnitParseResult Units, IReadOnlyList<DiagnosticInfo> Diagnostics)
```

The types are internal, as everything of the library is; a consumer is named in `InternalsVisibleTo`.

### What is half written

- **FR-009**: The parser keeps a unit that it could read in part, and marks in it what it left out. No diagnostic is given
  that only follows from that:
  - An `insert`, `set` or `on conflict … update` block that lost an assignment, or was not closed, is not said to be empty
    (ORM059) or to lack a member (ORM026), and nothing is said that depends on what an `insert` leaves out (a computed
    position in the conflict key, a generated key that is never met). What is wrong with the assignments that were read
    is still said.
  - A unit whose parameter list lost a parameter is not told of names it cannot find (ORM012, ORM024) or of a `when`
    that names none (ORM069). A parameter whose type is none (`x: In`) is lost in this sense, so that its uses are not
    told that the types do not compare.
  - Where the text ends right after an expression, what was to follow may have been part of it: it is not told that a
    `when` is missing (ORM061), that a value or a collection is not a condition or reads no member (ORM065, ORM071,
    ORM143), or, for a path that may end in a method without its `(`, of an unknown member (ORM011).

  A unit that anything is left out of has no plan.

  What is left:
  - A comparison, a sum or an assignment that stops short of its end may still be of the wrong type (ORM058 and the
    like): `u.id == u.name` before `.Length`.
  - A name that is half written is an unknown name.
  - `from u` at the end of the text is read as a source without an alias (ORM021), which is the parser's.
  - In a unit whose parameter list lost a parameter, a misspelled name is not told either, until the list is whole.
  - A closed block is what it says: `where u.name }` and `{ u.id = 1 }` are judged as written, wherever the cursor is.
  - A unit whose shape, projection, composition, `returning` or clause cannot be read is not judged at all.
  - A member whose type is none (`fax: Strin?`, or a type half written) is read as a reference to an entity that is not
    there: besides ORM002, a unit that compares it is told that it is a relationship (ORM065).

### Positions

- **FR-008**: A diagnostic about something written in a file has the span of it, never line 1, column 1 with no length.
  A diagnostic about a whole project or about the name of a file may have none.

## Invariants

- The generated C# does not change by a byte. In the snapshots of diagnostics only positions change.
- The library compiles for `netstandard2.0` inside the generator, reads no disk, references no package, and knows no
  LSP.
- The generator stays incremental: the cacheability tests pass as they are.
- No diagnostic gets a new id.

## Out of scope

The server and its protocol, the editors, tokens with trivia, partial units and recovery at a declaration, the index of
symbols, completion, hover, definition, references, rename and formatting.
