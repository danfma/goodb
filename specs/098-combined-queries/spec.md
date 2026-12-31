# Feature 098: One list from several queries

A statement of an account is its payments and its refunds, in one order and one page. Two queries and a merge in C# cannot
page over both. Decided by the owner in issue #136.

```goql
query statement(account: Uuid) {
  from e in (
    from p in Payment
    where p.account.id == account
    select { p.day; p.amount; kind = "payment"; reason = null }
  ) also (
    from r in Refund
    where r.account.id == account
    select { r.day; r.amount; kind = "refund"; r.reason }
  )
  order by e.day descending
  take 20
  select e
}
```

## The source

- **FR-001**: `from e in A also B [also C …]` gives the rows of every query, equal ones included, as `UNION ALL` does.
  `select distinct` removes them. There is no `union`.
- **FR-002**: `A` and `B` are a query in parentheses, which are always written, or a name that a `let` gave to one.
- **FR-003**: One query in parentheses is the source of a `from` too, without `also`.
- **FR-004**: A `let` may stand before the main `from`. There it only names a query in parentheses. It is optional and the SQL is
  the same with it and without it.
- **FR-005**: The clauses after the source are about all the rows. Those inside the parentheses, `order by` and `take`
  included, are about that query alone.
- **FR-006**: It works wherever a query has a source: a query, a `stream query`, an aggregate and a query in parentheses. Policies,
  session values and `when` hold inside each query.
- **FR-007**: `also` is no reserved word.

## The members

- **FR-008**: Members are matched by name, never by position. One that a query lacks is `ORM686`, at that query, with
  `name = null` as the way to correct it.
- **FR-009**: `T` with `T?` is `T?`. Numbers that C# converts by itself take the wider type, as in `? :`. Any other two types
  are `ORM686`. Two scalars over one type that are not the same scalar are a value of that type.
- **FR-010**: `null` may be the value of a member. It takes the type of the other queries and makes the member optional. Where no
  query gives a type it is `ORM686`.
- **FR-011**: `select e` returns every member, in the order of the first query, as a generated record.

## What is refused

- **FR-012**: A row lock (`ORM491` around the queries, `ORM492` inside one): the rows are of no table. A collection of an entity inside the parentheses (`ORM687`).
- **FR-013**: The queries name their members: a whole row and a value alone are `ORM687`, as members are matched by name. A
  reference is `ORM687` too, with a part of its key as what to write (`account = p.account.id`): its key has as many columns as its target
  says, and two references may lead to different entities.

## SQL

- **FR-014**: Every query lists its columns in one order, under the names of the members. A query with an `order by`, a page or
  `distinct` is a derived table of its own, as SQLite takes none of them inside `UNION ALL`. On PostgreSQL every value that is no
  column of the type of the member is cast to it, or `NULL` would be a text.

## Names and limits

- **FR-015**: The `when` of a query that is the source of the unit, or that a `let` before the `from` names, is its own wherever the
  name is read. What reads the name is not asked for the optional parameters of the query.
- **FR-016**: A source joins at most 64 queries, and a unit has at most 256 in its sources. A query of a name counts, with all that is
  in it, wherever the name is a source: names made of names would multiply. Any other reading of the name, as `count(name)` or a
  list of it, does not count here: the limit of what a query writes more than once holds it, as it holds every collection that a
  `let` names.

A list whose items are each of one of several types is another feature.
