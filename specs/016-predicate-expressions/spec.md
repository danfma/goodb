# Feature Specification: Predicate Expressions

**Feature Branch**: `016-predicate-expressions`

**Created**: 2026-12-24

**Status**: Draft

**Input**: Phase "F0" of the advanced access layer (`specs/015-advanced-access-layer/proposal.md`): a real expression tree for predicates, parameters written by their name alone (first drafted as `@name`), and `limit`/`offset`. Decisions by the maintainer on 2026-12-24: keep the symbolic operators `&&`, `||`, `!` (closeness to C#); parameters without a prefix, because `@` belongs to the annotations of the schema. Later the same day: use the C# spelling for clauses (`from p in Product`, `skip`, `take`, `ascending`, `descending`), but keep compound words apart (`order by`, never `orderby`); an optional filter must say when it applies (`where … when name`).

## Context

Today a `where` clause is a flat list of `member operator parameter` conditions joined by `&&`. It accepts no literals, `null`, grouping, `||` or `!`. Later phases (partial indexes, traits, JSON shapes, query builders) all need richer predicates, so this feature comes first.

Generating code from small samples on 2026-12-24 also showed three cases where an `optional` parameter is accepted without a diagnostic and then misbehaves:

| Case | What happens today |
|---|---|
| Filter through a relationship (`w.owner.name == name`) | The filter is always applied; when omitted it compares with `NULL` and the query returns nothing |
| Query whose `select` is a shape | The SQL selects the entity's columns instead of the shape's, so the result is read from the wrong columns |
| `update` / `delete` | `optional` is ignored and the parameter becomes required |

Feature 018 has since turned the first two cases, and an `optional` filter in a composition, into a build error (ORM040). This feature makes them
work and removes that error. The third case is unchanged.

Collections of a shape are aggregated in a lateral subquery (018), which PostgreSQL evaluates before `LIMIT`. For a page of 20 out of 5000 parents,
applying the limit last took 168 ms; choosing the page first, in a derived table, took 0.7 ms.

### The syntax

```goodbql
query search_products(category: String, skip: Int, size: Int, min_price: optional Decimal, text: optional String) {
  from p in Product
  where p.category.name == category && !p.discontinued
  where p.unit_price >= min_price when min_price
  where p.name == text || p.code == text when text
  order by p.unit_price descending, p.id
  skip skip
  take size
  select p
}
```

- **Reads** introduce a source with `from alias in Source`. **Writes** keep their target as it is: `insert Product p`, `update Product p`,
  `delete Product p`.
- **Words follow C#; compound words are separate**: `order by`, `not in`, `is not null`. `orderby` is an error that shows `order by`.
- **`where` may be repeated**, and the clauses are joined by `&&`.
- **`when name` covers the whole clause**: it is part of the command only if the caller supplied the value. It is decided before the query is sent.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Express real conditions (Priority: P1)

A developer writes the condition the business rule needs, combining alternatives, negation, grouping, constants and missing values, without splitting it into several queries or filtering in application code.

**Why this priority**: It is the largest gap in the language and every later phase depends on it.

**Independent Test**: Run queries, updates and deletes with composed predicates on every supported database and compare the affected rows with the expected set.

**Acceptance Scenarios**:

1. **Given** documents in several states, **When** a query uses `where (d.status == "published" || d.owner.id == user) && d.deleted_at is null`, **Then** it returns exactly the rows matching that grouping.
2. **Given** a predicate mixing `&&` and `||` without parentheses, **When** it runs, **Then** `&&` binds tighter than `||`.
3. **Given** a boolean member, **When** the developer writes `where !t.done`, **Then** only rows where it is false are returned.
4. **Given** two members of the same entity, **When** the developer writes `where b.start_at < b.end_at`, **Then** the comparison is between the two columns.
5. **Given** `update` and `delete` mutations, **When** they use the same composed predicates, **Then** only matching rows are affected.
6. **Given** a predicate comparing incompatible types, **When** the project builds, **Then** the build fails with an error at the offending expression.

---

### User Story 2 - A parameter reads as in C# (Priority: P1)

A developer writes a parameter by its name alone, as in a C# lambda or a LINQ query. A member always has the alias of its entity in
front, so inputs are still told apart from data.

**Why this priority**: It is a breaking change if it comes later, and its cost only grows with adoption.

**Why not `@name`**: an earlier draft wrote every parameter with `@`. The owner of the project decided that `@` belongs to the
annotations of the schema (`@primary id: Int;`), so a parameter takes no prefix. Because the prefix no longer protects against a
forgotten alias, the build does (FR-028 to FR-031).

**Independent Test**: Convert every schema file in the repository and confirm the generated C# method signatures are unchanged.

**Acceptance Scenarios**:

1. **Given** `query by_email(email: String) { from u in User where u.email == email select u }`, **When** it builds, **Then** the generated method takes a parameter named `email`.
2. **Given** a unit using `@email`, **When** it builds, **Then** the error states the spelling without `@` and points at the name.
3. **Given** a bare name that is not a parameter, a binding or a name introduced by a clause, **When** it builds, **Then** the error names it, its location and the closest name in scope, or `p.name` when the entity has that member.
4. **Given** `delete Product p where id == id`, **When** it builds, **Then** the build fails.

---

### User Story 3 - Optional filters that never surprise (Priority: P1)

A developer marks a filter as optional and can trust that omitting it removes the clause that names it and nothing else, whatever the query selects.

**Why this priority**: The three cases listed in Context fail silently today, including one that reads the wrong columns.

**Independent Test**: For each kind of query result, run the query with the optional value supplied and omitted, and check the rows and the result contents.

**Acceptance Scenarios**:

1. **Given** an optional filter through a relationship, **When** the value is omitted, **Then** the condition is not applied.
2. **Given** an optional filter in a query with a shaped, composed or `into` result, **When** the value is supplied or omitted, **Then** the result contains exactly the declared fields.
3. **Given** an optional parameter in a `where`, `skip` or `take` without a `when` that names it, **When** the project builds, **Then** the build fails and the message shows the clause with `when` added.
4. **Given** an optional parameter in the `where` of an `update` or `delete`, **When** the project builds, **Then** the build fails, because omitting it would widen the affected rows.
5. **Given** `where p.name == text || p.code == text when text`, **When** the value is omitted, **Then** the whole clause is absent; **When** it is supplied, **Then** both sides apply.
6. **Given** two optional clauses, **When** each combination of values is supplied, **Then** exactly the supplied clauses apply.

---

### User Story 4 - Limit and page results (Priority: P2)

A developer returns only a slice of the results, with fixed or caller-supplied sizes.

**Why this priority**: Very common, and independent of the richer predicates.

**Independent Test**: Page through an ordered data set on every supported database and check that the pages are complete and do not overlap.

**Acceptance Scenarios**:

1. **Given** an ordered query with `skip skip take size`, **When** it is called for consecutive pages, **Then** each row appears exactly once.
2. **Given** a shaped query with a to-many collection, **When** `take` is applied, **Then** it limits root rows, not collection items.
3. **Given** `skip` or `take` without `order by`, **When** the project builds, **Then** a warning says that the page contents are not deterministic.
4. **Given** `skip` without `take`, **When** the query runs, **Then** it works on every supported database.
5. **Given** a page of a shaped query with a collection, **When** it runs, **Then** only the children of the rows in the page are read, and the rows
   keep the requested order.

---

### User Story 5 - Match against a list (Priority: P3)

A developer filters by membership, with a fixed list or one supplied by the caller.

**Why this priority**: Useful, but it is the only part that needs a new kind of parameter, so it can ship last.

**Independent Test**: Query with fixed, empty, single and many-item lists on every supported database.

**Acceptance Scenarios**:

1. **Given** `where d.status in ["draft", "published"]`, **When** it runs, **Then** rows with either value are returned.
2. **Given** `where d.id in ids` with a caller-supplied list, **When** it runs, **Then** rows whose id is in the list are returned.
3. **Given** an empty caller-supplied list, **When** it runs, **Then** no rows are returned and no error occurs.

### Edge Cases

- `!a == b` is ambiguous to readers: it is rejected, and the message asks for parentheses.
- `x == null` and `x != null` are rejected, and the message suggests `is null` or `is not null`.
- A relationship that is absent on a row must not drop that row when another side of `||` matches.
- `update` and `delete` accept filters through a relationship (`where a.writer.name == name`). Until this feature ships they are a build error
  (ORM042): the path used to be ignored, and the filter compared the target's own column of the same name.
- Comparisons with a missing value follow SQL rules: `d.status != "draft"` does not return rows where `status` is missing. This differs from C# and must be documented.
- A row without a value for a sort key keeps the same place on every database, also across `skip` and `take` (FR-027).
- Text literals containing quotes or line breaks must reach the database unchanged.
- Negative literals in `skip` and `take` are rejected at build time.
- The former spellings (`from Product p`, `limit`, `offset`, `asc`, `desc`) and `orderby` are rejected with the replacement in the message.
- `when flag` on an `optional Bool` tests whether the value was supplied, not whether it is true.
- An alias, member or binding may be named `order`: the word is a clause only when `by` follows it.
- The same parameter may be used more than once in a predicate.

## Requirements *(mandatory)*

### Functional Requirements

**Expressions**

- **FR-001**: `where` in queries, updates and deletes MUST accept boolean expressions of any nesting depth built from comparisons, `&&`, `||`, `!` and parentheses.
- **FR-002**: Precedence MUST be, from tightest: `!`, comparison, `&&`, `||`. The generated SQL MUST preserve the authored grouping.
- **FR-003**: `!` MUST apply only to a boolean member or a parenthesized expression.
- **FR-004**: Operands MUST include members (including through to-one relationships), parameters, and string, number and boolean literals, on either side.
- **FR-005**: `is null` and `is not null` MUST be the only spellings for testing missing values.
- **FR-006**: The words `and`, `or` and `not` MUST remain rejected as logical operators, with a message naming the symbol to use. `not` is accepted only inside `is not null` and `not in`.
- **FR-007**: Operand types MUST be checked at build time, and errors MUST point at the offending expression.
- **FR-008**: `check` constraints MUST use the same expression rules. The database definition produced for every existing `check` MUST NOT change.
- **FR-009**: `in` and `not in` MUST accept a literal list in brackets (`["a", "b"]`, as in C#) or a list parameter, and the SQL text MUST NOT depend on the number of items in a list parameter.

**Parameters**

- **FR-010**: Parameters MUST be written by their name alone in declarations and uses, because `@` belongs to the annotations of the
  schema. `@name` in a unit MUST be rejected with a message showing the name without `@`. Members MUST be read through their alias,
  in calculations too; the member list of a shape names members and keeps them bare.
- **FR-011**: Generated method names, parameter names and parameter types MUST NOT depend on how a parameter is written.
- **FR-028**: Two names of one scope (parameter, alias, `with` binding) MUST be a build error naming both, and an inner scope MUST NOT
  hide an outer name. The command of each `with` binding is a scope of its own, which sees the parameters and the bindings before it.
- **FR-029**: A bare name that is none of those MUST be a build error suggesting the closest name in scope, or `p.name` when the entity
  in scope has that member.
- **FR-030**: A comparison of an expression with itself MUST be a build error everywhere. Each condition joined by `&&` at the top of
  a `where` MUST read a member; inside `||` one made of parameters and literals stays valid. `check` conditions are not affected.
- **FR-031**: A calculation assigned to a member that uses a bare name equal to that member, without reading the member through its
  alias, MUST be a build error. `p.total = total`, `p.total = p.total + total` and `p.total += total` stay valid.
- **FR-032**: Words that are a clause name (`order`, `by`, `from`, `skip`, `take`, `when`, …) MUST stay usable as parameter names,
  decided by position. `true`, `false`, `null` and `not` MUST be refused as names, with a message.
- **FR-012**: `where <condition> when name` MUST be part of the command only when the caller supplied `name`, for every kind of query result and for filters through relationships. Inside such a clause the parameter may be used anywhere, including `||` and `!`. `when` accepts one optional parameter, or several joined by `&&`.
- **FR-013**: An optional parameter MUST be rejected at build time in a clause whose `when` does not name it, and in the `where` of an update or delete, with or without `when`.
- **FR-022**: The generated method MUST declare its parameters in the order of the unit. An optional parameter before a required one MUST be a build error, instead of being moved to the end as today.
- **FR-023**: No parameter name may collide with a name used by the generated code. A parameter called `writer` compiles today and sends the wrong value.

**Paging**

- **FR-014**: Queries MUST accept `skip` and `take`, in that order, after `order by` and before `select`, each with an integer literal or parameter.
- **FR-015**: `skip n when n` and `take n when n` MUST follow FR-012.
- **FR-021**: In a shape with a collection, the page MUST be chosen before the children are aggregated: filters, `order by`, `skip` and `take`
  apply in a derived table over the root, as in `FROM (SELECT a.id, a.name … ORDER BY … LIMIT 20) a CROSS JOIN LATERAL …`, with every column of
  the root named. The outer query MUST sort again,
  because a join does not keep the order of a derived table.

**Clauses**

- **FR-024**: A query MUST introduce its source as `from alias in Source`. Targets of `insert`, `update` and `delete` keep `Target alias`.
- **FR-025**: Sort directions MUST be `ascending` and `descending`; compound clause words MUST be written apart (`order by`).
- **FR-026**: `where` MAY be repeated in a unit; the clauses are joined by `&&`.
- **FR-027**: `order by` MUST place a missing value as C# `OrderBy` does, on every database: first when `ascending`, last when
  `descending`. PostgreSQL states it (`NULLS FIRST`, `NULLS LAST`) only for a key that can be missing: an optional member, or a member
  reached through an optional reference. SQLite already orders this way, and its SQL does not change. In a paged shape both the derived
  table and the outer query state it. How indexes are created does not change, so a default PostgreSQL index does not serve such a sort.
  `order by` names members of the root entity only, so no key is reached through a reference yet.

**Cross-cutting**

- **FR-016**: All values from callers MUST be sent as bound parameters, never as SQL text.
- **FR-017**: Queries without optional parameters MUST keep SQL that is fully fixed at build time. Queries with them MUST only select among fragments fixed at build time.
- **FR-018**: Existing units, once converted to the new syntax, MUST return the same results as before.
- **FR-019**: Editor grammars, documentation, samples and every schema file in the repository MUST use the new syntax, and a migration note MUST describe the breaking change.
- **FR-020**: The internal representation of expressions MUST keep the source location of every node and allow a node to be replaced by another expression, so traits, builders and generic units can reuse it.

### Key Entities

- **Expression**: A typed tree of comparisons, logical operators, members, parameters and literals, with source locations. Shared by `where` and `check` now, and by later phases.
- **Parameter**: A caller input with name, type and whether it is optional or a list.
- **Conditional clause**: A clause and the parameters whose presence activates it.
- **Page window**: The optional `skip` and `take` of a query.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Every acceptance scenario that runs a query gives the same rows on all supported databases.
- **SC-002**: 100% of the three silent failures listed in Context either work or fail the build with a located message.
- **SC-003**: Converting the repository's schema files changes zero generated method signatures.
- **SC-004**: Zero existing `check` definitions change, so upgrading produces no new migration for an unchanged schema.
  One exception: a `check` that writes a unary `+` is now defined without it, because SQLite compares `+column`
  without the type of the column.
- **SC-005**: Every rejected form in this document produces a message that states the replacement and points at the exact location.
- **SC-006**: Existing performance budgets and ahead-of-time compilation checks pass with no new warnings.
- **SC-007**: On PostgreSQL, the plan for a page of a shaped query reads the children of the page's rows only.

## Assumptions

- The project has no published packages yet, so the breaking syntax changes need a migration note and clear errors, not an automatic converter.
- SQL missing-value rules are kept, instead of emulating C# equality, because emulation would change query plans and surprise people reading the SQL.
- Optional filters in writes stay refused until query builders define a guard against a command left without any filter.
- Provider operators and functions, arithmetic, aggregates, keyset paging, indexes, JSON navigation, traits, builders and generic units are out of scope.
- Predicates over to-many relationships (`any`, `all`) are out of scope and remain a build error.

## Dependencies

- Built on features 017 (explicit transactions), 018 (typed collections) and 020 (`JsonText`), all merged. Operand checks (FR-007) replace the
  comparison rules of 018 and 020 (ORM040, ORM041) and must keep the restrictions on JSON types.
