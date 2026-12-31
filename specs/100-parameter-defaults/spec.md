# Feature 100: What a parameter is when it is left out

`optional String` said two things with one word: the value may be missing, and the caller may leave it out. Decided by the
owner in issue #252: `?` says the first, `=` says the second, and `optional` leaves the language.

```goql
query search(name: String?, code: String? = null, size: Int = 20) {
  from p in Product
  where p.name == name when name
  where p.code == code when code
  order by p.id
  take size
  select p
}
```

```csharp
Search(string? name, string? code = null, int size = 20, CancellationToken cancellationToken = default)
```

## The declaration

- **FR-001**: `?` after the type says that the value may be missing. `= value` says what the parameter is when the caller
  leaves it out. Each stands without the other: `Int? = 20` takes `null` too.
- **FR-002**: `= null` needs the `?`.
- **FR-003**: `= literal` is a number, a text, `true` or `false`, of the type of the parameter. A `Char` takes a text of one
  character. Every other type (dates, `Uuid`, `Json`, `Bytes`, the key of an entity, a scalar with `@csharp`) takes only
  `null`.
- **FR-004**: What C# cannot hold as a constant of the type is `ORM001` at the value, and no error of the generated code. A
  `Decimal` that C# would round is one of these. A number under zero for `skip`, `take` or `pick` is `ORM068`.
- **FR-005**: A parameter without a default comes before those with one (`ORM063`).
- **FR-006**: A mutation gives no parameter a default (`ORM062`). `name: String?` stays as it is there.
- **FR-007**: A list of values may be missing as `List<Int>? = null`, in a query. Elsewhere a collection of values is never
  missing (`ORM333`), and neither is `List<Int>?` without the default.
- **FR-008**: The key of an entity follows the same rules: `room: Room? = null`, `room: Room? by (tenant_id, code) = null`.

## The use

- **FR-009**: `when p` takes any `T?` of a query, with a default or without, and holds when the value is not null. Under it
  `p` is a value that is there. A parameter that cannot be missing is `ORM069`, and so is every `when` of a mutation.
- **FR-010**: A default changes the signature and nothing else. Outside `when` a `T?` with a default is what one without it is
  (052): it is not compared nor searched for, and it may be selected, sorted by, and given to `??` and `is null`.
- **FR-011**: A `where`, `skip` or `take` that needs a parameter with `= null`, and does not name it in its `when`, is
  `ORM061` with the clause to write. "Needs" is any use but on the left of `??` and in `is null`: a `count` over a missing
  value is a number, and would hide it.
- **FR-012**: What a `let` made of a missing value stays missing under `when`. It is not compared there (`ORM065`).
- **FR-013**: The SQL of what was `optional T` is the same, and so is its C#.

## The old word

- **FR-014**: `optional` before a type is `ORM001` that shows the line to write, `code: String? = null`, or `code: String?` in a
  mutation. A parameter may be named `optional`.
- **FR-015**: `tooling/convert-annotations` rewrites it in the queries of schema files, of C# strings and of Markdown. In a
  mutation, where it never compiled, it is left for a hand.

No diagnostic is new. `ORM061`, `ORM062`, `ORM063`, `ORM065`, `ORM069` and `ORM333` say it in the new words.

## Out

- Defaults that are a date, a `Uuid`, a list, a call or an expression.
- Defaults of the parameters of a `function` and of the members of a `record`.
