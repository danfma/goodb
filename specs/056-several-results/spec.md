# Feature 056: a query without `from`

A query that needs several results at once — such as a page of rows and the total count — or a single aggregate over a table
does not have a main `from`. It writes its values directly in `select`, and the database answers them in one statement, one
round trip, and one row.

```goql
query orders_page(customer: Uuid, offset: Int) {
  select {
    items = (from o in Order where o.customer.id == customer order by o.day descending skip offset take 20 select o { id, total }),
    total = (from o in Order where o.customer.id == customer select o).Count(),
    has_open = (from o in Order where o.customer.id == customer && o.open select o).Any()
  }
}

query order_count(customer: Uuid) {
  select (from o in Order where o.customer.id == customer select o).Count()
}
```

## Form and values

- The body has zero or more `let` clauses followed by one `select`. There is no `from`, `where`, `join`, `order by`,
  `skip`, `take`, row lock, or `distinct` at the top level (`ORM375`).
- `select { name = value, … }` returns a generated `partial record` `{Unit}Result`, or the type named by `into Type`
  after `}`. An empty `select { }` is `ORM375`.
- `select value` returns the value itself, with no wrapper record. `into` directly after a single value is `ORM059`;
  `into` inside a parenthesized collection query targets its element type.
- Each value may be a query in parentheses (collection or aggregate, feature 026), a call of a declared database function
  (feature 042), a parameter (required, nullable `Type?`, or custom `@csharp` scalar), a `let` name, `session::name`,
  `std::now()`, or an expression over them.
- A parenthesized query that gives one row at most is not added here; only what feature 026 already has applies.
- Aggregates over no rows follow the rules of feature 026: `Count` is `0`, `Any` is `false`, `All` is `true`, `Sum` is `0`,
  and `Average`, `Min`, and `Max` are `null`.

## `let`, `into`, optional filters, groups, and policies

- `let name = value` before `select` may name a parenthesized query (reused by aggregates or members) or a scalar value
  (computed once when read more than once).
- `into` works on the top-level `select { … }` and on any nested shape or parenthesized query inside it (feature 046).
  An `into` on a query whose rows are not part of the result is `ORM401`.
- Optional parameters (`optional Type`) and `when` guards work on `where`, `skip`, and `take` inside parenthesized queries
  of a query without `from`. Using an optional parameter directly in `select` or `let` without `when` is `ORM065`.
  Inside a query **with** `from`, `when` in parentheses remains `ORM140` (feature 026).
- Negative arguments to `skip`/`take` parameters inside parenthesized queries throw `ArgumentOutOfRangeException`.
- Queries without `from` work inside `group`, bind `session::x` values, and enforce `@postgres::policy` on every table
  referenced by their subqueries.

## Return type and snapshot

- Because there is always exactly one row, the generated method returns `ValueTask<{Unit}Result>` (or `ValueTask<T>` for
  `select value`), not `IAsyncEnumerable`.
- This holds for the queries of feature 042 too, which select only calls of declared functions and were streams (042 FR-014).
  A declared function gives one value. Where the database gives several rows for it (`RETURNS SETOF`), or none, the method
  throws `InvalidOperationException`: it never picks one.
- All values are computed in one SQL statement (`SELECT …`, with `FROM (SELECT 1) AS "__one"` on PostgreSQL when lateral
  collections or computed `let` joins are present), so every value sees the same snapshot of the database. What a `VOLATILE` function of PostgreSQL reads by itself at
  `read committed` is outside of it.
- A condition or a page under a `when` inside another one is left out with the one around it, with all that stands for it.

## Diagnostics

Existing diagnostics are reused:

| Code | What |
| --- | --- |
| `ORM375` | Query without `from` uses a row clause (`where`, `join`, `order by`, `skip`, `take`, `for …`), `distinct`, an empty `select { }`, or tokens after `select` |
| `ORM059` | `into` on a single-value `select` |
| `ORM401` | `into` on a parenthesized query whose rows are not returned |
| `ORM061`, `ORM065`, `ORM069` | Optional parameter and `when` rules |
| `ORM037` | Collection inside a collection |
| `ORM028`, `ORM064`, `ORM115`, `ORM117` | Duplicate or unusable names |
