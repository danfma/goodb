# Feature 104: `any` and `all` in the `where` of an update and of a delete

A mutation could not say "cancel the batches that have no items": an aggregate in it was `ORM612`. A query says it already.
Decided by the owner in issue #292.

```goql
mutation cancel_empty(owner_id: Uuid) {
  update Batch b
  where b.owner.id == owner_id
    && !any(from item in BatchItem where item.batch.id == b.id)
  set { b.status = "Cancelled" }
}
```

```sql
UPDATE batch AS b SET status = 'Cancelled'
WHERE owner_id = $1 AND NOT EXISTS (SELECT 1 FROM batch_item item WHERE item.batch_id = b.id)
```

## What is taken

- **FR-001**: `any` and `all` over a query in parentheses, in the `where` of an `update` and of a `delete`, wherever such a command is
  in a mutation. No new syntax.
- **FR-002**: The query is translated by what translates one of a `query` (`AggregatePlanner`), so it means the same, and the policies
  and session values of the tables that it reads hold.
- **FR-003**: The query may read the table that is written, under another name. It sees the rows as they were before the statement.
- **FR-004**: With `order by` and `take` (088) it is judged with the rest of the `where`, before the rows are chosen.
- **FR-005**: What the row reads through a reference beside the query is joined around both, so that a missing reference does not
  decide for the query.

## What is refused

- **FR-006**: `count` and the other aggregates in a mutation, a collection by its name, and `any` and `all` in every other place of one
  stay `ORM612`, whose message says where the two may be written. Inside the query, what a query takes is taken.
- **FR-007**: A `when` inside the query, at any depth, is `ORM612`: a filter that is left out writes more rows.
- **FR-008**: The data statements of a migration take none of it.
- **FR-009**: A condition that cannot be translated leaves no command, also where the reason is told with the schema.

## What it does not do

Another transaction may add a row between what `any` reads and the end of the statement. Goodb takes no lock by itself: the guide
says how to lock the parent, or to let a foreign key decide.
