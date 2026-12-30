# Feature Specification: Aggregates as Functions and `group … by … into`

**Feature Branch**: `087-aggregates`

**Created**: 2026-12-29

**Status**: Approved syntax (Part 1: #23 aggregates as functions; Part 2: #30 `group … by … into g`; Part 3: #125 the
short form `collection.each.member`)

**Replaces**: the method-with-lambda aggregate forms of [026](../026-let-and-subqueries/spec.md) (FR-030) and
[037](../037-value-collections/spec.md) (`Count()`). Result types, empty-collection semantics, null handling,
exact `Decimal`, overflow rules, nesting limits, and `List` ordering stay those of 026 (FR-027, FR-031 to FR-039).

## Context

A GoodbQL query is written in clauses, and what computes over rows is a function. Previously, aggregates used
C#-style methods with lambdas (`c.orders.Sum(o => o.total)`), mixing a second style into a clause-based language
and leaving no natural way to write grouped aggregates (`GROUP BY`, `HAVING`, `FILTER (WHERE …)`).

Part 1 (#23) turns every aggregate into a function (`count`, `any`, `all`, `sum`, `average`, `min`, `max`) over a
collection, a `let` naming one, or a query written directly inside the parentheses. Part 2 (#30) builds `group by`
and group-level aggregates over the same functions.

```goql
query customers_with_totals(minimum: Decimal) {
  from c in Customer
  let total_spent = sum(from o in c.orders select o.total)
  where total_spent > minimum && any(from o in c.orders where o.status == "paid")
  select { c.id, total_spent, orders = count(c.orders) }
}
```

## Before and after

| Today | From now on |
| --- | --- |
| `c.orders.Count()`, `c.orders.Any()` | `count(c.orders)`, `any(c.orders)` |
| `c.orders.Count(o => o.paid)`, `c.orders.Any(o => o.paid)` | `count(from o in c.orders where o.paid)`, `any(from o in c.orders where o.paid)` |
| `c.orders.All(o => o.total >= minimum)` | `all(from o in c.orders select o.total >= minimum)` |
| `c.orders.Sum(o => o.total)`, and `Average`, `Min`, `Max` | `sum(from o in c.orders select o.total)`, and `average`, `min`, `max` |
| `(from o in Order where … select o).Count()` | `count(from o in Order where …)` |
| `p.tags.Count()` | `count(p.tags)` |

### Example of each line

```goql
# 1. Whole collection: count(c.orders), any(c.orders)
query active_customers() {
  from c in Customer
  where any(c.orders)
  select { c.id, orders = count(c.orders) }
}

# 2. Filtered collection: count(from o in c.orders where …), any(from o in c.orders where …)
query paid_customer_orders() {
  from c in Customer
  where any(from o in c.orders where o.paid)
  select { c.id, paid_orders = count(from o in c.orders where o.paid) }
}

# 3. Universal condition: all(from o in c.orders select …)
query high_value_customers(minimum: Decimal) {
  from c in Customer
  where all(from o in c.orders select o.total >= minimum)
  select c
}

# 4. Scalar summaries: sum, average, min, max
query customer_order_stats() {
  from c in Customer
  select {
    c.id,
    total = sum(from o in c.orders select o.total),
    mean = average(from o in c.orders select o.total),
    smallest = min(from o in c.orders select o.total),
    largest = max(from o in c.orders select o.total)
  }
}

# 5. Query over an entity (without inner parentheses): count(from o in Order where …)
query paid_order_count() {
  select count(from o in Order where o.paid)
}

# 6. Collection of values stored on a row: count(p.tags)
query product_tag_counts() {
  from p in Product
  select { p.id, tags = count(p.tags) }
}
```

## Part 1: Aggregates as functions (#23)

### Form and arguments

```text
aggregate := ('count' | 'any' | 'all' | 'sum' | 'average' | 'min' | 'max') '(' argument ')'
argument  := query_body | collection_or_let
```

- **FR-001**: The aggregate functions are `count`, `any`, `all`, `sum`, `average`, `min`, and `max`. Each takes
  exactly one argument: a collection of a row (including conditional `x?.collection`), a collection of values
  (column-stored 037, entity-backed 047 `from:`, or table-backed 048 `table:`), the name of a `let` that names
  one, or a query written directly inside the parentheses without inner parentheses of its own (`from x in …`).
- **FR-002**: `count` and `any` need no `select` clause when their argument is a query (`count(from o in Order where o.paid)`,
  `any(from o in c.orders where o.paid)`). A `select` clause MAY still be written — in particular `select distinct …`
  inside `count(…)` or `any(…)` works as before — and when present is still validated.
- **FR-003**: `all` takes a query (or a `let` naming a query) that selects a single `Bool` expression
  (`all(from o in c.orders select o.total >= minimum)`). Calling `all` on a bare collection or a query without a
  single `Bool` `select` is an error (`ORM610` / `ORM611`).
- **FR-004**: `sum`, `average`, `min`, and `max` take a query that selects one value, a `let` naming one, or an
  entity-backed value collection (`from:`, 047). Calling them on a collection of entities or a query that omits
  `select` or selects a shape/composition/whole row is `ORM610`. Passing a value whose type is not accepted
  (`sum`/`average` require numeric; `min`/`max` require numeric, text, or temporal) is `ORM611`.
- **FR-005**: Inside an aggregate function, `from x in <source>` accepts an entity, a row collection path
  (`c.orders`, `b?.orders`, `o.customer.orders`), a `let` that names a collection (of rows or single values), an
  entity-backed value collection (`from:`, 047), or a table-backed collection (`table:`, 048). Standalone queries in
  parentheses keep their existing source rules (026, 047, 048).
- **FR-006**: There is no `count(distinct …)` form: a query with `select distinct` inside `count(…)` works as
  before (`count(from o in c.orders select distinct o.code)`). Writing `count(distinct …)` is refused (`ORM610`)
  telling the author to write `count(from x in … select distinct …)`.
- **FR-007**: A parenthesized query passed directly as the argument (`count((from o in Order select o))`) is
  refused (`ORM610`) with guidance to drop the extra parentheses.

### Semantics and SQL parity

- **FR-008**: Result types, empty-collection behavior (`sum` of nothing is `0`; `average`/`min`/`max` of nothing
  are `null`; `count` is `0`; `any` is `false`; `all` is `true`), `All` with three-valued `null` (false when
  unknown), exact `Decimal`, integer/decimal overflow, nesting limits (026 FR-038), and `List` ordering (026
  FR-027) are unchanged.
- **FR-009**: The generated SQL for every equivalent query is byte-for-byte identical to the SQL generated by the
  removed method forms, on both PostgreSQL and SQLite.

### Methods that remain, names, and disallowed contexts

- **FR-010**: Methods that ask one value stay methods: `StartsWith`, `EndsWith`, `Contains`, `ContainsKey`,
  `ToLower`, `ToUpper`, `Trim`, `Length`, and date/time properties (e.g. `Year`).
- **FR-011**: The seven aggregate names (`count`, `any`, `all`, `sum`, `average`, `min`, `max`) are NOT reserved
  keywords. A member, row alias, parameter, `let`, entity, query, mutation, group, or module MAY have any of these
  names. Only a call `name(…)` resolves to the aggregate function; bare `name` or `row.name` stays an ordinary
  name.
- **FR-012**: A schema `function` declaration with any of the seven aggregate names (`function count(…)` etc.)
  cannot be distinguished from an aggregate function where called and is reported at its declaration (`ORM614`).
- **FR-013**: Where row aggregates are refused today (`@check`, `@postgres::policy`, `@index(…, where:)`,
  `@default`, `mutation`, and queries with row locks `for update` / `for share` etc.), they remain refused with
  messages using the new function form (`ORM612`, `ORM093` in `else update if`, `ORM491` on row locks). Counting a
  column-stored value collection (`count(p.tags)`, 037) reads a column of the row itself and remains allowed in
  mutations and row-locked queries, just as `p.tags.Count()` was.
- **FR-014**: On a column-stored value collection (037, without `from:` or `table:`), only `count(col)` is
  supported. `any(col)`, `all(col)`, `sum(col)`, `average(col)`, `min(col)`, `max(col)`, and `from x in col` are
  refused (`ORM613`).

### Removal of old forms and conversion

- **FR-015**: The removed method forms (`.Count(…)`, `.Any(…)`, `.All(…)`, `.Sum(…)`, `.Average(…)`, `.Min(…)`,
  `.Max(…)`) are errors (`ORM105`) whose message writes the equivalent new form using the names of that query.
  `tooling/convert-annotations` rewrites all removed forms across `.goql`, Markdown code blocks, and `llms.txt`:
  renaming any lambda parameter that would shadow a name in scope, leaving what it cannot safely read, remaining
  idempotent when run twice, and never touching C# code.

## Part 2: `group … by … into g`, with aggregates over the group (#30)

```goql
query sales_by_shop(since: DateTime) {
  from o in Order
  where o.placed_at >= since
  group o by shop = o.shop into g
  let revenue = sum(from o in g select o.total)
  where count(g) > 10
  order by revenue descending
  select {
    g.shop,
    revenue,
    orders = count(g),
    paid = count(from o in g where o.status == "paid"),
    buyers = count(from o in g where o.status == "paid" select distinct o.customer)
  }
}
```

Part 2 compiles `GROUP BY`, `HAVING`, `COUNT(*) FILTER (WHERE …)`, and `COUNT(DISTINCT …) FILTER (WHERE …)` into
one statement on PostgreSQL and SQLite.

- **FR-020**: `group <rows> by <key>, … into <name>` may appear at most once in a query, after the clauses that
  choose the rows (`from`, `join`/`left join`, pre-group `where`/`let`). All three parts (`group <rows>`,
  `by <key>, …`, `into <name>`) are required. A key is `name = value` or a path, which takes the name of its last
  member (`by o.shop, o.status` gives `g.shop` and `g.status`); duplicate key names are an error telling the author
  to name one (`ORM615`).
- **FR-021**: `into g` is where the rows end and the groups begin. After it, only `g`, the parameters, and what is
  declared after `into g` (`let`) are in scope. Reading a pre-group alias or `let` after `into g` is an error
  telling the author to read it from the group or make it a key (`ORM617`).
- **FR-022**: After `into g`, `where`, `let`, `order by`, `skip`, `take`, `select`, and `select distinct` apply to
  groups in the order written. `where` before `group` filters rows (`WHERE`); `where` after `into g` filters
  groups (`HAVING`). There is no `having` keyword.
- **FR-023**: `g` is a collection of the grouped rows, with the keys as its members (`g.shop`, `g.status`). The
  aggregate functions of Part 1 take `g` just like any other collection: `count(g)`, `any(g)`,
  `sum(from o in g select o.total)`, `all(from o in g select o.paid)`,
  `count(from o in g where o.status == "paid")`,
  `count(from o in g where o.status == "paid" select distinct o.customer)`. There is no special shorthand form for
  a group (no `count(o where …)`, no `count(distinct …)`, and no `sum(g.total)`; the short form of Part 3
  serves a group as any other collection). A key hides nothing: a member of
  a grouped row is read only through `from o in g`.
- **FR-024**: A query over `g` inside an aggregate function takes `where` and `select`, and `select distinct`
  inside `count`. `join`, `let`, `order by`, `skip`, `take`, and another `group` inside a query over `g` are
  refused with a clear error (`ORM618`), as is selecting `g` or a query over `g` as a collection of the result
  (`ORM617`).
- **FR-025**: `group o by …` keeps the row of `o`. With a `join`, or for a `let` from before,
  `group { o.total, c.rate, net } by … into g` says what is kept, as a shape does, and `from x in g` reads
  `x.total`. Of a `left join`, a member that was not found is `null`, and what is counted is asked with
  `where x.id != null`.
- **FR-026**: A to-one reference used as a key groups by its key column(s) and exposes the typed entity key of
  [086](../086-relations/spec.md) (`g.shop` projects `ShopKey`, compares with keys of the same type via `==`/`!=`,
  exposes parts such as `g.shop.id`, and refuses plain scalars with `ORM634`); to group by a member of the target,
  write `by shop = o.shop.name`. A `null` key forms its own group. Uncomparable types (`Json`, `JsonText`, collections)
  cannot be group keys (`ORM616`). `Decimal`, `DateTime`, and text form the same groups on PostgreSQL and SQLite as
  `==` does (including `Decimal` values differing only in scale).
- **FR-027**: Result types, null handling, and empty-group values follow [026](../026-let-and-subqueries/spec.md)
  (`sum` of nothing is `0`; `min`/`max`/`average` are `null`; `count` is `0`; `any` is `false`; `all` is `true`).
- **FR-028**: Writing an aggregate over the rows of a query without `group` stays an error (`ORM619`), whose
  message shows the rowless query form from [056](../056-several-results/spec.md).
- **FR-029**: A query in parentheses may have `group … by … into g`, with the same rules, and be the source of
  `count(…)` or a collection of the result. Works with `stream query`, `into` of a record in `select`, optional
  `when` filters before the group, policies, and session values. Refused with row locks (`ORM491`) and for
  collections of an entity in `select` (`ORM617`, as there is no single row to attach them to).
- **FR-030**: `group` and `by` are NOT reserved keywords: they remain free as names (members, aliases, parameters,
  `let`, entities, units).

## Part 3: the short form of an aggregate of one member (#125)

| Long form | Short form |
| --- | --- |
| `sum(from o in c.orders select o.total)` | `sum(c.orders.each.total)` |
| `max(from r in p.reviews select r.score)` | `max(p.reviews.each.score)` |
| `sum(from o in g select o.total)` | `sum(g.each.total)` |

- **FR-031**: `<collection>.each.<member>` is the argument of `sum`, `average`, `min` or `max`, and stands nowhere else
  (`ORM640`). `count`, `any` and `all` do not take it.
- **FR-032**: The collection is what `from x in …` takes there by a name or a path: a collection of an entity, one of records
  in a table, a `let` that names a collection, or a group. Anything else, an entity included, is `ORM641`.
- **FR-033**: Exactly one member of the item follows: no path, no method, no second `each`, no calculation (`ORM642`, which
  shows the long form with the names of the query). `each` alone never means all the members (`ORM643`). A path through a
  reference may be taken later without a break.
- **FR-034**: The parser reads the short form as the query of the long one, so the SQL, the type, null, the empty
  collection and the rounding are the same. A calculation over the result is free.
- **FR-035**: `each` is not reserved. Where a path through a member of that name is a collection itself, it is read as such.
  A key of a group cannot have the name (`ORM644`), because `g.` gives the keys too.
- **FR-036**: In the four functions, completion offers `each` and `each.<member>` after a collection, a `let` of one and a
  group, with the members that the function takes, and only those after `each.`.

Ruled out: `orders..total` (a range in C#), `orders[*].total` (an editor goes back over the dot), `orders.*.total` (all the
columns in SQL), `sum(total of orders)` (the member comes before its collection), `@orders.total` (an annotation),
`orders$total`, and `item_of(orders).total` (it reads as one item).

## Diagnostics

### Part 1 (#23)

| Id | When |
| --- | --- |
| ORM105 | Removed aggregate method form (`.Count(…)`, `.Any(…)`, `.All(…)`, `.Sum(…)`, `.Average(…)`, `.Min(…)`, `.Max(…)`); shows the new function form using the query's names |
| ORM610 | Aggregate function argument is missing, extra, parenthesized redundantly, uses removed `count(distinct …)`, not a collection/query, or lacks the required `select` clause |
| ORM611 | Aggregate value has an incompatible type (`all` non-`Bool`; `sum`/`average` non-numeric; `min`/`max` non-numeric/text/temporal) |
| ORM612 | Aggregate function used where aggregates are not allowed (`@check`, `@policy`, `@index(where:)`, `@default`, `mutation`) |
| ORM613 | Unsupported aggregate or `from` query over a column-stored value collection (only `count(col)` is supported) |
| ORM614 | Schema `function` declared with an aggregate name (`count`, `any`, `all`, `sum`, `average`, `min`, `max`) |

### Part 2 (#30)

| Id | When |
| --- | --- |
| ORM615 | Invalid `group … by … into …` clause (repeated, missing part, duplicate key names, invalid placement, or in rowless query / mutation) |
| ORM616 | Invalid grouping key or grouped row payload (uncomparable key such as `Json`, `JsonText`, or collection; invalid `group { … }` field) |
| ORM617 | Pre-group alias/`let` read after `into g`, `g` or query over `g` selected as a result collection, or entity collection selected after `group` |
| ORM618 | Unsupported clause inside a query over `g` (`join`, `let`, `order by`, `skip`, `take`, nested `group`, or `select distinct` outside `count`) |
| ORM619 | Row-level aggregate written without `group` (suggests rowless query form) or invalid group-level use |

### Part 3 (#125)

| Id | When |
| --- | --- |
| ORM640 | `each` outside the argument of `sum`, `average`, `min` or `max` |
| ORM641 | What stands before `each` is not a collection |
| ORM642 | Something other than exactly one member after `each` |
| ORM643 | `each` with no member after it |
| ORM644 | A key of a group named `each` |

## Tooling and documentation

- **Grammars**: both Tree-sitter (`tooling/grammar/goodbql-tree-sitter`) and TextMate
  (`tooling/grammar/goodbql-textmate`) highlight the aggregate functions (and `group … by … into` in Part 2) and
  remove the obsolete lambda highlight rules.
- **Language server**: completion offers the 7 aggregate functions in value positions (and what goes inside their
  parentheses: `from`, collections in scope, and `let` collections); in Part 2, `g.` offers the group keys; hover
  describes each aggregate function and group key; semantic tokens classify aggregate function names as built-in
  library functions (`function` + `defaultLibrary`).
- **Texts**: update `docs/guides/queries-and-mutations.md`, `llms.txt`, `tooling/RELEASES.md` (marking the break
  with before and after), `CLAUDE.md` (three lines summarizing Feature 087), and `docs/status.md` (in Part 2).

## To prove

- **Part 1**: Byte-for-byte identical generated SQL across every converted `.goql` of the repository before and
  after; every aggregate function on PostgreSQL and SQLite (collections, `let`, queries with/without `select`,
  `select distinct`, read-values `from:`, table collections `table:`, column value collections, rowless queries,
  non-reserved names); `ORM105` suggestions with query names; `ORM610`–`ORM614`; converter idempotency, lambda
  shadowing rename, unread preservation, and untouched C#; completion, hover, semantic tokens, and grammar tests.
- **Part 2**: On PostgreSQL and SQLite: null keys, an empty table, `where` on both sides, a page of groups,
  distinct under a condition, a `left join`, a shape of two aliases (`group { … }`), policies, and `Decimal` keys
  that differ only in scale; `ORM615`–`ORM619`; `ORM140` no longer naming grouping; grammars, LSP (`g.` gives the
  keys), and docs (`docs/status.md` included).
