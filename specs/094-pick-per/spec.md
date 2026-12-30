# Feature 094: The First Rows Of Each Key (`pick n per key`)

`take` cuts a result. `pick` chooses, of the rows of each key, the first ones (#137):

```goql
query current_prices() {
  from p in Price
  order by p.since descending
  pick 1 per p.product
  select p
}
```

## The clause

- **FR-001**: `pick <n> per <key>, …` keeps, of the rows of each key, the first `n` in the order of the `order by` before
  it. `n` is an integer literal or an integer parameter, as `take` takes; a negative parameter throws
  `ArgumentOutOfRangeException` before anything is sent, and `0` keeps no row. It takes no `when`.
- **FR-002**: An `order by` before it is required (`ORM667`, an error). One in a query that is the source counts, since its
  rows come in that order. The order that a `List` has of its own does not: it is not written.
- **FR-003**: The chosen rows keep that order. An `order by`, `skip` or `take` after it holds for the chosen rows, and the
  keys of a second `order by` go before those of the first, as after a page.
- **FR-004**: A `where` before it chooses the candidates; one after it chooses among the chosen. After a page, it chooses
  among the rows of the page. It may be written more than once: each holds for what the one before it left.
- **FR-005**: A key is what a key of `group` is: a reference stands for its key (every part of it), null is one key, and a
  type that cannot be compared, a collection, a whole row, a query and an aggregate are refused (`ORM679`). A key is not
  returned, so it needs no name when it is computed. It reads the row: a fixed value is refused.
- **FR-006**: It works in a query, in a `stream query`, in a query in parentheses (there the rows are those of the owner),
  in the argument of an aggregate, and after a `group`, whose keys and aggregates it may be ordered by.
- **FR-007**: It is refused with a row lock (`ORM491`), in an `update` or a `delete` (`ORM650`), and in a query over a
  group, `from x in g` (`ORM618`).
- **FR-008**: `pick 2` without `per` is an error that shows `take 2` and `pick 2 per …`; `take 2 per x` is one that shows
  `pick 2 per x` (`ORM679`). `pick` and `per` stay free as names.
- **FR-009**: Completion offers `pick` after an `order by`, after everything that it offers there already.

Rows that tie have no stated order, as in any `take`: end the order with a key.

## The SQL

`row_number()` numbers the rows of each key in a block of its own, and the block around it keeps those up to `n`. What
follows `pick` goes in that outer block, as what follows a page does.

```sql
SELECT … FROM (
  SELECT p.*, row_number() OVER (PARTITION BY p.product_id ORDER BY p.since DESC) AS "__pick0" FROM price p
) p
WHERE p."__pick0" <= 1
ORDER BY p.since DESC
```

A `LATERAL` for each key was measured against it, on PostgreSQL 17, over a million rows with an index on `(key, at desc)`,
for the first row of each key:

| SQL | 200 keys | 250 000 keys |
| --- | --- | --- |
| `row_number()` | 646 ms | 666 ms |
| `LATERAL` over `SELECT DISTINCT key`, compared with `=` | 150 ms | 631 ms |
| `LATERAL` over `SELECT DISTINCT key`, compared with `IS NOT DISTINCT FROM` | 14 748 ms | not measured |
| `LATERAL` over the keys read by a recursive skip of the index | 4 ms | not measured |

- `row_number()` reads each candidate once, in the order of the index where there is one, and stops numbering a key at
  `n` (`Run Condition`). Its cost is that of the candidates, whatever the keys are.
- `LATERAL` is faster with few keys and that index. But null is a key (FR-005), and the comparison that finds it does not
  use the index: that is the third line. It also writes the source twice, with its joins, its conditions and its
  parameters, and has no form over a `group`.
- The recursive skip needs one plain key, not null, with an index, which the generator cannot know of a query.

So both databases get `row_number()`. The syntax promises nothing of it, so a form for the narrow case may come later.

## Out of it

Aggregates over a window (a running total, a rank, a moving average): they add a value to each row instead of choosing
rows, and would have a form of their own.
