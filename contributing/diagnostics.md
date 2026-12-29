# Adding A Diagnostic

The build, the language server and the tool say the same `ORM` errors, from one list: `DiagnosticDescriptors`, in
`src/Goodb.Language/Diagnostics/DiagnosticDescriptors.cs`.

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
8. If people will meet it often, put it in the table of mistakes of `llms.txt`, which no test reads.

A rule that a half-written unit breaks has to stay quiet there: test it with `ProjectCheck.Run`, as
`CoalesceAssignmentUnfinishedTests` does. The generator stops at the syntax error, so a test of the generator passes and
the editor still says too much.
