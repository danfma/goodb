# Feature Specification: Generated types as `internal`

**Feature Branch**: `060-internal-types`

**Status**: Implemented

A project that keeps its persistence in one assembly does not want the generated types seen from outside.

## The property

```xml
<GoodbAccessibility>internal</GoodbAccessibility>   <!-- public, the default, or internal -->
```

It is a property of the project, read as `GoodbNamingConvention` is: the value is trimmed, and its case does not matter.
Unset or empty is `public`.

## What it holds for

- Every type that the generator declares at the level of a namespace: entities, key records, result records, session value
  records, group structs, the classes of queries, mutations and groups. What is already `internal` or `file` stays so.
- Members stay `public`: in an `internal` type they are seen by the assembly only.
- With `public`, the output does not change by a byte.
- The other part of a `partial` type that the user writes may say `internal` or nothing. One that says another
  accessibility is the C# error `CS0262`.
- A type of the user named by `into`, or by `@csharp`, may be `internal`.

## Diagnostics

- `ORM495` (error): the value is neither `public` nor `internal`. The generated types are then `public`, so the build says
  nothing else of them. `ORM496` and `ORM497` are not used.

## Tools

- The language server reads the property from the project file and `Directory.Build.props`, and says `ORM495` at the start
  of the first source file of the project, as the protocol has no diagnostic of a project.
- `goodb migration` reads the snapshot that the assembly registers when it is loaded, which was `internal` already: no
  change.

## Out of scope

- An accessibility per type or per module.
