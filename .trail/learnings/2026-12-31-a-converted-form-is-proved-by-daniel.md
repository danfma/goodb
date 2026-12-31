---
title: "A converted form is proved by compiling the part that the compiler already reads, since parentheses reach the SQL"
author: Daniel
date: 2026-12-31
branch: feat/issue-303
cost: { minutes: 48, tokens: 559347 }
id: l-99c070d3
scope: repo
status: active
src: agent
touches:
  - tests/Goodb.SourceGeneration.Tests/AggregateConverterTests.cs
  - tests/Goodb.SourceGeneration.Tests/LineEndsConverterTests.cs
  - tests/Goodb.SourceGeneration.Tests/OneSyntaxConverterTests.cs
  - tooling/RELEASES.md
  - tooling/convert-annotations/convert-annotations.cs
  - contributing/language.md
---

## Decided
The converter keeps the parentheses around what a method was called on, although a function does not need them. Parentheses that a user writes are written in the SQL too, and the conversion must leave the SQL as it was.

The search of a collection was proved with the present compiler: only that form was converted in a copy, both copies were built, and the generated code was compared.

## Tried and ruled out
Taking the redundant parentheses away, for a text that reads better. It changes the SQL.

Taking a converted text for right because it reads right. The comparison found two cases that nobody saw by reading: a binding that is read only after "in" is refused by the compiler, and a fallback value before "in" needs parentheses that the SQL then shows.

## Watch out
A field that only a path names loses its name when the path becomes a call, and whatever reads that field has to follow the new name.

In the code: `LetUses` does not count the name on the right of `x in t` (ORM012). Build both copies with `-p:EmitCompilerGeneratedFiles=true` and compare the files under `obj`; the schema snapshot always differs, since it holds the text.
