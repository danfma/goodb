# Feature Specification: `let`, subqueries and simple aggregates

**Created**: 2026-12-25 | **Status**: Implemented in phases P-A to P-E

**Input**: the approved direction for the query language, pieces P02 (computed value and subquery) and P05 (outer join).
Where that proposal writes a parameter as `@name`, it is `name` here, and `orderby` is `order by`.

## Scope

In: a block as a source of rows; `let`; a query in parentheses; `Any`, `All`, `Count`, `Sum`, `Average`, `Min`, `Max` over a
collection; `select distinct`; `join … on` and `left join … on` with `?.`.

Out, each a build error when written: `group`, `window`, `traverse`, arrays in a row, a second `from`, a list parameter or a
collection as the source of a top-level query, and all of the above inside a `mutation` or a `check`.

## User scenarios

```goql
query top_customers(country: String, minSpent: Decimal) {
  from c in Customer
  where c.country == country
  let total_spent = c.orders.Sum(o => o.total)
  where total_spent > minSpent
  order by total_spent descending, c.id
  select {
    c.id,
    c.name,
    total_spent,
    recent = (from o in c.orders order by o.date descending, o.id take 3 select { o.id, o.date, o.total })
  }
}

query categories_with_products() {
  from c in Category
  left join p in Product on p.category == c.name
  order by c.name, p?.id
  select { category = c.name, product = p?.name ?? "(none)" }
}
```

## Requirements

### Clauses

- **FR-001**: After `from`, the clauses `where`, `let`, `join`, `left join`, `order by`, `skip`, `take` MAY be written in any
  order and repeated, and apply in the order they are read; `select` is last.
- **FR-002**: `skip` comes before `take`. `take` then `skip`, two `skip` or two `take` with no other filtering or ordering clause
  between them are errors (ORM025).
- **FR-003**: `where`, `join` or `order by` after `skip` or `take` applies to the rows of the page. The result keeps the earlier
  order, after the new one if there is one.
- **FR-004**: Consecutive `order by` clauses keep the behaviour of 016: their keys follow one another.

### `let`

- **FR-010**: `let x = <expression>` names a value for every later clause, written bare. It MUST NOT repeat a parameter, an
  alias, or another name in scope (ORM064). The same holds for an alias and for the argument of a lambda.
- **FR-011**: A value used twice MUST be computed once per row. On SQLite the step that computes it is a
  `WITH … AS MATERIALIZED`; on PostgreSQL a lateral subquery that is not flattened.
- **FR-012**: A `let` computes its value for the rows the earlier `where` clauses kept.
- **FR-013**: A `let` MAY name a collection (`c.orders` or a query in parentheses). It is a definition: each use reads it again,
  as a deferred LINQ sequence does. Its names mean what they meant where it was named.
- **FR-014**: A `let` MUST NOT use an optional parameter, since it has no `when`.

### Query in parentheses

- **FR-020**: `( from x in <source> clauses select … )` is a collection. The source is a collection of a row in scope
  (`c.orders`) or an entity.
- **FR-021**: It MAY be a member of the result (`name = (…)`), bound by a `let`, or the receiver of an aggregate. Elsewhere it
  is an error.
- **FR-022**: Its `select` is `{ x.member, … }`, `{ name = expression, … }`, a shape `x { … }`, or one value `x.member`. An entity
  as a whole (`select x`) is refused: its members are listed.
- **FR-023**: An alias or `let` of an outer block MAY be used inside; an inner one MUST NOT be used outside, and MUST NOT repeat
  an outer one.
- **FR-024**: The whole query is one statement. A nested collection travels as in spec 018: one typed array per column on
  PostgreSQL, one JSON array per column on SQLite.
- **FR-025**: `order by`, `skip` and `take` inside the parentheses hold for the collection of each row.
- **FR-026**: `when` inside the parentheses is refused (ORM140), and so is a collection inside a collection (ORM037).

### Collections of a `List` and a `Map` (030)

- **FR-027**: A query in parentheses, or an aggregate, over a `List` MUST read it in the order of the list. The keys of its
  `order by` go first and the order of the list breaks their ties, as a stable sort does in LINQ; so a page inside it is
  chosen the same way every time. A page still needs an `order by` (FR-025). A `distinct` result is ordered only by what it
  selects. An aggregate that does not depend on an order states none.
- **FR-028**: Over a `Map`, a query in parentheses gives a list in no stated order. A query in parentheses never gives a
  `Map`: `key:` belongs to the shape of the member (034).
- **FR-029**: The collection of a row that a `left join` may not have found is written `x?.collection`, as a source too. It is
  empty where there is no row.

### Limits of nesting

- **FR-038**: Queries in parentheses and aggregates nest at most 8 deep, in the text or through the names `let` gives; a `let`
  is made of another at most 32 deep; clauses follow a page at most 32 times; an expression is at most 512 levels deep with
  the values it names; and a query has at most 65536 parts, counting each time what is written more than once: a named
  collection, the value a lambda names, and the keys of an order in the pages after it. Over a limit, the build fails
  (ORM001).
- **FR-039**: Another name of a value that is written where it is read, read twice, is computed once (FR-011).

### Aggregates and `distinct`

- **FR-030**: Over a collection of the row or a query in parentheses: `Any(x => …)?`, `All(x => …)`, `Count(x => …)?`,
  `Sum(x => …)?`, `Average(x => …)?`, `Min(x => …)?`, `Max(x => …)?`. Without a lambda, `Sum`, `Average`, `Min` and `Max` need a
  query that selects one value.
- **FR-031**: `All(p)` is false when `p` is unknown for some element, as C# gives for a lifted comparison with null.
- **FR-032**: Result types: `Any`/`All` are `Bool`; `Count` is `Int`; `Sum` of `Byte`/`Short`/`Int` is `Int`, otherwise the type
  of the values; `Average` of whole numbers is `Double`, otherwise the type of the values; `Min`/`Max` are the type of the values.
- **FR-033**: `Sum` of nothing is 0. `Average`, `Min`, `Max` of nothing are null, so their type is nullable. A null value is
  skipped, as in C#.
- **FR-034**: `Decimal` aggregates are exact on both databases. `Average` of `Decimal` follows the division of the language
  (12 decimal places, half away from zero).
- **FR-035**: A sum or count that does not fit its type MUST fail, never wrap.
- **FR-036**: A filter over a collection MUST NOT multiply the rows of the outer block.
- **FR-037**: `select distinct` removes equal results. Its `order by` keys MUST be selected values (ORM144), and it MUST NOT hold
  a collection or a `JsonText` value (ORM143). A key is a selected value when both are written alike, in any parentheses, or
  when one is the name of a `let` and the other spells its value; a name inside a longer expression is not opened. A key of
  an earlier page that is not selected chooses the page and does not order the result, if the result has keys of its own. `Any` of a page of distinct values takes no lambda.

### Joins

- **FR-040**: `join x in Entity on <condition>` and `left join x in Entity on <condition>`; the condition reads a member of `x`.
- **FR-041**: After a `left join`, a member of `x` is written `x?.member` (ORM141 otherwise) and is nullable; `?.` anywhere else is
  an error (ORM142). Inside its own `on`, `x.member` is written.
- **FR-042**: `x is null` and `x is not null` test whether a `left join` found no row.
- **FR-043**: `select x` of a joined alias is not supported: its members are listed.

### Pages

- **FR-050**: The page is chosen before the children of its rows are read (016 FR-021): the collections, and the aggregates that
  only the result needs.

### Small defect

- **FR-060**: A clause word after `in`, `skip`, `take` or `when` is not taken for a parameter; a parameter declared with such a
  name still is. Both parsers use one list of those words.

## Diagnostics

| Id | When |
| --- | --- |
| ORM140 | A clause or form that is not supported yet |
| ORM141 | A member of the optional side of a `left join` written without `?.` |
| ORM142 | `?.` where nothing is optional |
| ORM143 | A collection or an aggregate used where it cannot be |
| ORM144 | A key of `order by` that a `distinct` result does not select |

## Success criteria

- Each scenario returns the same rows on PostgreSQL and SQLite.
- The SQL of the queries that existed before is unchanged.
- `EXPLAIN` shows that the children are read once per row of the page.
- The generated code stays free of reflection and runtime SQL compilation.
