# Feature 078: `??=`, and `??` in the conditions of the schema

`??` was in `where`, `order by`, `select`, `let`, `insert` and `set` (025, FR-014). `??=` was nowhere, and a `@check` and a
policy refused `??`.

```goql
update Lease l where l.id == id
set { l.touched_at ??= std::now(), l.note ??= note ?? "none" }
```

## `??=`

`a.x ??= value` is `a.x = a.x ?? value`, and nothing else: it is read so by the parser, so the types, the diagnostics and
the SQL are those of the long form, byte for byte. `value` is all that follows, a `? :` included, as in C#.

It goes where `+=` goes: `set`, the `update` of `on conflict`, and the data statements of migrations. An `insert` and an
`overwrite` refuse it as they refuse `+=`, since there is no stored row. It is not an expression.

What it takes on the left is what `??` takes: a value member that may be missing, or a `String`. Refused with a message
that speaks of `??=`:

- a required member that is no `String`: there is nothing to fall back from;
- `??= null`: a missing value would stay missing; a `null` in a branch is refused as in `a.x ?? (c ? y : null)`;
- an item of a `Map` (`p.titles[key] ??= v`), since `p.titles[key] = p.titles[key] ?? v` does not build;
- a reference, held by one column or several. `l.owner ?? x` is no value in the language, and one `COALESCE` for each
  column of a key would mix two keys. A collection of values is refused, as its long form is.

The row counts as updated, and its `@concurrency` member counts, even where each value was there. In an upsert the left
side is the stored row. It is one statement, so two that run at once do not overwrite one another.

## `??` in `@check` and policies

It was refused because a check took only what 016 gave it, and 025 left the rest out. Both databases compute `COALESCE`
alike, so it is written as `COALESCE(a, b)`, with the casts of `@postgres::column_type` (044) of a comparison. The types
are those of 025 and the result is a condition where one is asked for. The `where:` of an
`@index` or a `@unique` (063) is read as a check is, with the same refusal.

A whole number that stands for a `Double`, in `ratio ?? 3`, stays whole in SQLite and would be divided as one, so there
the `COALESCE` of a `Double` is written `CAST(… AS REAL)`.

A `??` over a `Decimal` or a `Float` stays refused in a `@check` (`ORM132`). SQLite keeps a `Decimal` as text and compares
its column by the collation of the column, which a function loses: `COALESCE(price, 0) < 5` compares a text with a number
and is false for `1`. A `Float` is rounded where a column or a literal is compared, and the fallback is not. A policy is of
PostgreSQL alone, and takes both.

A check passes where its condition is unknown, so a missing value passes `@check(level <= 5)` and also
`@check(level != 3)`; `??` says what a missing value counts as: `@check((level ?? 0) <= 5)`.

## Diagnostics

None new.

## Not here

`??=` on an item of a `Map` or on a reference, and `?:`, `like` and calls in a `@check`.
