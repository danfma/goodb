# Adding A Diagnostic

The build, the language server and the tool say the same `ORM` errors, from one list: `DiagnosticDescriptors`, in
`src/Goodb.Language/Diagnostics/`.

It is one partial class in a file for each subject, `DiagnosticDescriptors.<Subject>.cs`. A new descriptor goes in the
file of what the user wrote wrong, and the variants of one number stay together, in one file: the page of the number takes
its title from the first of them.

| Subject | What is there |
| --- | --- |
| `Syntax` | What is not written as the language writes it, and annotations that nobody knows |
| `Projects` | Modules, names and generated names, units and groups, extensions, properties of the project |
| `Types` | Value types, literals, scalars, column types, sizes, casts, JSON, time zones |
| `Entities` | Members, constraints, checks, `rules`, generated values, external entities |
| `Relations` | Links, references, keys of several columns, `@when_deleted` |
| `Collections` | `Set`, `List`, `Bag`, `Map`, records and collection tables |
| `Indexes` | Indexes and their conditions, and the conflict target that they answer |
| `Queries` | Names, aliases, clauses and conditions of queries, `into`, groups and aggregates, row locks, `pick`, sources |
| `Mutations` | Inserts, updates, upserts, `atomic` blocks, `stream` |
| `Functions` | Functions and their calls |
| `Views` | Views and materialized views |
| `Policies` | Policies, roles and session values |
| `Migrations` | `.goml` files, the command line, and a database that differs from the schema |

What is of no subject, the `Category` and the types of a reported diagnostic, is in `DiagnosticDescriptors.cs`.

1. Take the number after the highest one, open pull requests included. A number that was taken away is not used again.
2. Add the descriptor. The message says what is wrong and what to write instead.
3. Report it at the position of what the user wrote. A rule of one file is in the model, one of several files comes
   after `SchemaLinker`, and one of the project alone (no file is its place) is in `ProjectSettings.Problems`.
4. A **warning** about a file never goes among the diagnostics of its parsed model, which would leave the file unread.
   See [the language](language.md).
5. List it in `src/Goodb.SourceGeneration/AnalyzerReleases.Unshipped.md`, with its category and severity. The analyzer
   of Roslyn does not see these descriptors; `AnalyzerReleaseTests` does.
6. Add the folder `tests/Goodb.Parity.Tests/Corpus/<ORMnnn>`, a small project that breaks the rule. Its files end in
   `.corpus`, so that nothing takes them for schemas of the repository. An error that only a database or a migration can
   give goes in the lists at the top of `ParityTests` instead.
7. Add its page, `docs/diagnostics/examples/<ORMnnn>.md`, with an example that gives it and one that does not. Tests run
   both (`DiagnosticExamplesTests`, and `RuntimeDiagnosticExamplesUseCases` for `verify: runtime`). A page that cannot
   be written yet is a line in `docs/diagnostics/missing-examples.txt`. One of the two has to be there.
8. The code that is generated beside the error has to compile, or people read errors of C# in files that they did not
   write. Tests compile it for the project of step 6 and for the example of step 7 (`GeneratedCodeAfterErrorsTests`,
   `DiagnosticExamplesTests`). A file with an error generates nothing by itself. A rule about several files says what is
   left out in `WithheldDeclarations`. A type that an example names with `@csharp` goes in
   `GeneratedCodeCompilation.TypesOfTheExamples`. The Roslyn of these tests is older than that of the SDK, and
   misses some errors in extension blocks (`CS0542`).
9. If people will meet it often, put it in the table of mistakes of `llms.txt`, and what stands around its
   samples in `LlmsTextPlaces`: each sample of the row is compiled.

A rule that a half-written unit breaks has to stay quiet there: test it with `ProjectCheck.Run`, as
`CoalesceAssignmentUnfinishedTests` does. The generator stops at the syntax error, so a test of the generator passes and
the editor still says too much.
