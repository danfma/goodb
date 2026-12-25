# Plan: `let`, subqueries and simple aggregates

## The IR: a block is a source of rows

Today `SqlIr` has two query statements: `SelectStatement` (one table, bare columns) and `JoinedSelectStatement` (aliased table,
joins, collections, and a `PageSource` special case for the derived table of a page). Both become one node:

```text
SelectBlock : SqlStatement
  From      RowSource                 TableSource(table, alias?) | BlockSource(SelectBlock, alias, materialized)
  Joins     [SqlJoinClause]           SqlJoin(TableSource, kind, on) | ComputeJoin(alias, name, value)
  Items     [SqlSelectItem]           ExpressionItem | CollectionItem
  Where     [SqlExpr]                 conjuncts; ConditionalExpr for `when`
  OrderBy   [SqlOrderExpr]
  Take, Skip
  Distinct
```

`SelectBlock` is a statement, and, inside a `BlockSource`, a source of rows. Inside an expression it is a subquery
(`ScalarExpr(block)`, `ExistsBlockExpr(block, negated)`), and inside a `CollectionItem` it is the rows of a collection.

The present queries are cases of it, not paths next to it:

| Query | Block |
| --- | --- |
| plain (`select p`, flat projection) | `TableSource` without alias, column items without alias: the same text as before |
| navigated filter, shape, composition | `TableSource` with alias, `SqlJoin`s for the to-one references |
| paged query with collections | a block whose `From` is a `BlockSource` holding the page: its `where`, `order by`, `skip`, `take`; `PageSource` is deleted |
| collection of a shape (009/018) | `CollectionItem` over a block: from the child table, correlated by the backlink |

A `BlockSource` of the statement renders in one place, so `FROM (SELECT …) "a"` of a page and of `take 3 where …` are the same
code, as are the conditional fragments inside it. The rows of a collection are written as fixed text by each dialect. A join
reads a table only: joining a block is left to the features that need it. `ExistsExpr`, of the conditional commands, stays
beside `ExistsBlockExpr`.

### Sealing a block

One operation makes a block the source of another: the outer parts are rewritten so that a column of an alias that only the inner
block defines is read from an export of it (`"a"."$total.total"`). A column of the root keeps its name, so the statements that
exist keep their text. It is used when:

1. a page has to be chosen before the collections or subqueries of its result are read (016 FR-021);
2. a clause follows `skip`/`take`;
3. (SQLite only) a value has to be materialized before the clauses that use it.

The rewrite is one visitor over `SqlExpr` and `SelectBlock`, which also reaches the correlated columns inside subqueries.

### Computed once

The planner keeps a `let` inline when it is read once or is trivial (a column, a parameter, a literal). Otherwise it adds a
`ComputeJoin`, and reads it as a column:

- PostgreSQL: `CROSS JOIN LATERAL (SELECT <value> AS "x" OFFSET 0) "$x"`; `OFFSET 0` keeps the planner from flattening the
  subquery, which would compute the value once per use.
- SQLite has no lateral: the renderer lowers the block into `WITH "__step0" AS MATERIALIZED (SELECT …, <value> AS "$x.x" FROM … )
  SELECT … FROM "__step0" …`, sealing the inner part. Conditions that do not read the value stay inside, so the order of the clauses
  holds.

Another name of a value that is written where it is read, itself read twice, is computed too (FR-039); of a column, a
parameter or a constant it is not.

A collection `let` is a definition and is inlined at each use.

### Collections and aggregates

- A collection with no order, page, `distinct` or computed element keeps the SQL of 018. So does a `List` (030), also after
  the keys of a query: its order is total and is stated inside each aggregate. A `join` can give an element twice, which makes
  the order no longer total, and the next rule applies.
- Otherwise the elements come from a derived table (`SELECT <values>, row_number() OVER (ORDER BY …) AS "__n" … ORDER BY … LIMIT …`)
  and every `array_agg` / `json_group_array` is `ORDER BY "__n"`, a unique key, so the columns stay aligned.
- An aggregate is a block with one item. When its selector reads no column of the inner rows, the values are computed in a derived
  table first: otherwise SQL makes it an aggregate of the outer query.
- `Any` is `EXISTS`; `All(p)` is `NOT EXISTS … (p) IS NOT TRUE`.
- `Decimal` on SQLite uses the aggregates `goodb_decimal_sum`, `_avg`, `_min`, `_max`, registered with the collation.

### Aliases

The name written in the query is the SQL alias, unless an alias in scope where the source is, or a reference of the root
(whose join is named after it), has it, in any case of letters: then it gets a suffix (`o#2`). Siblings may share a name.
A value computed once (`$x`) is different: its alias is its own in the whole statement.

## Front end

- `QueryModel` holds the clauses in source order, instead of one list per kind.
- The expression parser gets `=>`, `?.`, and a query in parentheses, which it delegates to the unit parser.
- One list of clause words for both parsers.

## Phases

| Phase | Content | Proof |
| --- | --- | --- |
| P-A | `SelectBlock`, `RowSource`, renderers; present queries moved; the small defect | snapshots and conformance unchanged |
| P-B | `let`, clause order, sealing, computed once | conformance on both; SQL tests |
| P-C | query in parentheses | conformance, `EXPLAIN` |
| P-D | aggregates, `distinct`, SQLite functions | conformance, exact `Decimal` |
| P-E | `join`, `left join`, `?.`; grammars and docs | conformance |

## Risks

- Byte identity of existing SQL during P-A: guarded by the Verify snapshots and the emit tests.
- Provider differences in aggregate types: casts in the renderers, proven on both databases.
