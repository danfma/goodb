# Feature 099: Views (`view`, `external view`, `@materialized`, `refresh`)

**Status**: Approved (#155). It is built in three parts, which land one at a time. What the issue left open was decided
afterwards, and [What was decided, and why](#what-was-decided-and-why) has the reasons.

Every example is over this module:

```goql
module sales

session tenant_id: Uuid

entity Sale {
  id: Uuid @primary
  tenant_id: Uuid @default(session::tenant_id)
  shop: Uuid
  amount: Decimal
  status: String

  rules {
    postgres::policy(tenant_id == session::tenant_id)
  }
}

entity Shipment {
  id: Uuid @primary
  shop: Uuid
  weight: Decimal
}
```

What a database does was run and not read: [What was run](#what-was-run) has the versions, and (R1) is a line of it.

## 1. `view`

```goql
view ShopRevenue {
  from s in Sale
  where s.status == "paid"
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.amount) }
}
```

PostgreSQL:

```sql
CREATE VIEW "sales"."shop_revenue" ("shop", "total") WITH (security_invoker = true) AS
SELECT "s"."shop", … FROM (
  SELECT COALESCE(sum("s"."amount"), 0) AS "__ga0", "s"."shop"
  FROM "sales"."sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop"
) "s"
```

SQLite:

```sql
CREATE VIEW "sales.shop_revenue" ("shop", "total") AS
SELECT "s"."shop", goodb_decimal_fit(goodb_decimal_sum("s"."amount"))
FROM "sales.sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop"
```

The whole text of both, as `EnsureCreated` runs it, is in [the generated C#](#the-generated-c).

- **FR-001**: The body is a query, and its SQL is the one that a `query` of that text has. A `view` is a declaration of
  the schema, beside `entity`. Its name is `PascalCase`, and the database gets the name that an entity of that name
  would, or that of `@table("…")` before it, with `schema:` as an entity takes it.
- **FR-002**: Its members are those of the `select`, with their types and their `?`, in that order. The SQL names the
  columns in front of the query, so no name depends on what a database would choose. The `select` is `{ … }` of values
  and references, each with a name. A nested object, a collection and a whole row are refused.
- **FR-003**: A reference in the `select` is a member that a query may follow (`r.shop.name`): the view has the columns
  of its key, under the names that the reference would have in an entity. Should following it cost too much in part 1,
  the member is its key alone, and following it is refused.
- **FR-004**: An `order by` is refused where neither `take` nor `pick` follows it: no database promises the order of a
  view to who reads it. `std::now()` is taken, and is the time of the read.
- **FR-005**: It is read wherever an entity is read: `from`, `join`, a query in parentheses, a shape, a `stream query`,
  and another view. No view has a key type or a `GetAsync`, a materialized one with a `primary` included: a query that
  compares the members reads by them.
- **FR-006**: It is never written: `insert`, `update`, `delete` and a row lock are errors of the build, also over a view
  that PostgreSQL would write through (R9).
- **FR-007**: Its values are written in the text of the SQL, as those of a check are. Neither database takes a parameter
  in a view (R10), and the literals of a query are parameters today.
- **FR-008**: On PostgreSQL it always has `security_invoker = true`, whether or not it reads a table with a policy. That
  needs PostgreSQL 15 (R1).
- **FR-009**: On SQLite a view calls the functions `goodb_*` where a query does, so another tool that opens the file
  reads the tables and not such a view: `no such function`. It also cannot rename a table or a column, or drop a column,
  of **any** table of the file while there is such a view (R14). The guide says so, and FR-041 is what it means for
  `script`.
- **FR-010**: `EnsureCreated` makes the views that are missing: after the tables with their foreign keys, policies and
  indexes, and each after the views that it reads. It asks for each on both databases. One that is there is left as it
  is, as a table is. A table of that name is no view, so the `CREATE VIEW` fails and says it.

## 2. `external view`

```goql
external view ShopRevenue { shop: Uuid; total: Decimal }
```

| PostgreSQL | SQLite |
| --- | --- |
| nothing is made; a unit reads `"sales"."shop_revenue"` | nothing is made; a unit reads `"sales.shop_revenue"` |

- **FR-011**: It declares the members of a view that the project does not make. It is read as a `view` is and never
  written, and no migration creates, alters or drops it. It takes `@table("…")` before it, and its members
  `@column("…")` and `@postgres::column_type("…")`, as those of an `external entity` do.
- **FR-012**: `apply`, `status` and `baseline` look for it as they do for an `external entity`: that it is there and is
  a view (materialized ones included), and each declared column with its type. A difference is `ORM436`. On SQLite a
  column that is computed has no declared type (R15), so there only its name is compared. `apply` and a script ask right before
  the migration that declares it, where a pending one before that has a `sql` block for the database, which may
  make it, and before anything runs otherwise (#331). Of a declaration that another follows they refuse only what the last one
  would refuse too. `baseline` asks what `apply` asks first, and `status` all of it.
- **FR-013**: `status` warns when it reads a table that has row level security, directly or through other views, and the
  view that reads the table directly has no `security_invoker`, or any view on the way is materialized. What the views
  over the first one have does not matter: one with the option over one without it gave the rows of every tenant (R3),
  and one without it over one with it gave those of the policy (R13). A materialized one holds the rows that its owner
  read, wherever it stands. The question is one recursive query of the catalog. That of a materialized view of the
  migrations is another one, with its own times (FR-019).
- **FR-014**: An `external entity` over a view is an error that says `external view`. Only the database knows that it is
  one, so the error is that of `apply`, `status` and `baseline` (`ORM436`), and not of the build. It is a **break**:
  such an entity could be written, where the database let it, and one with a `primary` loses its key type and its
  `GetAsync`. For one with a `primary` the error also has the query to write instead, over the members of that key, and
  so has the entry of `tooling/RELEASES.md`:

  ```goql
  query shop_revenue_by_shop(shop: Uuid) {
    from r in ShopRevenue
    where r.shop == shop
    select r
  }
  ```

  ```csharp
  var before = await session.GetAsync(new ShopRevenueKey(shop));
  var after = (await session.ShopRevenueByShop(shop)).SingleOrDefault();
  ```

- **FR-015**: The history of a project that had such an `external entity` stays valid. `create` writes `external view
  sales.ShopRevenue { … }`, which takes the place of the `external entity` of that name in the replay, and runs nothing.
  What is looked for is what the last migration says. The way back is the same.

## 3. `@materialized`

```goql
@materialized
view DailySales {
  from s in Shipment
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.weight) }

  rules {
    primary(shop)
    index(total desc)
  }
}
```

`Shipment` has no policy.

| PostgreSQL | SQLite |
| --- | --- |
| `CREATE MATERIALIZED VIEW "sales"."daily_sales" ("shop", "total") AS SELECT … WITH DATA` | `CREATE VIEW "sales.daily_sales" ("shop", "total") AS SELECT …` |
| `CREATE UNIQUE INDEX "daily_sales_pkey" ON "sales"."daily_sales" ("shop")` | nothing |
| `CREATE INDEX "daily_sales_total_idx" ON "sales"."daily_sales" ("total" DESC)` | nothing |

- **FR-016**: The annotation says how the result is kept. What the view is, its members and its units do not change with
  it.
- **FR-017**: On SQLite it is a plain view, whose rows are always the present ones. A program that has to see old rows
  until a `refresh` cannot be tested there, and the guide says so.
- **FR-018**: `rules` takes `primary`, `unique` and `index`, and only on a materialized view. PostgreSQL has no
  constraints on one (R6), so `primary` and `unique` are unique indexes. SQLite indexes no view (R15), so there they
  hold nothing: rows that break them are found on PostgreSQL alone. They name members and call no function (101): the
  migrations follow the functions that tables and queries call (#311), and not those of the rules of a view. The query may
  call it, and the rule names that member.
- **FR-019**: One that reads a table with a policy is refused, also through other views. It has no row security (R7):
  what it holds is what its owner read, and everybody who may read it reads all of it. Over an `external view` or an
  `external entity` the build cannot know, and takes it. `apply` and a script ask the database before the view is made, by
  the names that it reads, so that no rows are read for nothing. They ask again at the end of **every** migration,
  whatever its file has in it, with one statement for all the materialized views that the schema had at any moment of it:
  each that is there is followed from its oid down to the tables. Row level security under one refuses the migration
  whole. An `adopt` reads no rows and is asked about at that end alone. One `without transaction` is asked before its
  first statement, of those that are there then, and refused with nothing done; and after its last one, as it may turn it
  on itself: its statements stay then, and it is not recorded. `EnsureCreated` asks before it makes the view and of one
  that is there, and then says which statements drop it, as it changes none itself. `status` says it of every one that is
  there, also where it differs from what the migrations made. A view that an earlier migration left to something else is
  not asked about. What a function reads is not known, and row level security of a parent or a partition that no view names is none
  of the view: PostgreSQL applies the policies of the table that is named.
- **FR-020**: It is made with its rows. PostgreSQL refuses to read one that was made without them (R6). `std::now()` in
  one is refused: it would be the time of the refresh on PostgreSQL and that of the read on SQLite.

## 4. `refresh`

```goql
mutation refresh_sales() {
  refresh DailySales
}

mutation refresh_sales_beside_readers() {
  refresh DailySales concurrently
}
```

| | PostgreSQL | SQLite |
| --- | --- | --- |
| `refresh DailySales` | `REFRESH MATERIALIZED VIEW "sales"."daily_sales"` | nothing is sent |
| `refresh DailySales concurrently` | `REFRESH MATERIALIZED VIEW CONCURRENTLY "sales"."daily_sales"` | nothing is sent |

- **FR-021**: The first takes an `ACCESS EXCLUSIVE` lock, which stops who reads the view until the transaction ends. The
  second takes an `EXCLUSIVE` one, which lets them read, and stops another `refresh` (R8).
- **FR-022**: `concurrently` needs a `primary` or a `unique` of the view, or the build refuses it. A `unique` with
  `where:` is not enough: PostgreSQL refuses it (R6).
- **FR-023**: Both run in a transaction, in an `atomic` block and after other statements of the mutation, whose rows
  they see. A rollback brings the old rows back (R8).
- **FR-024**: The role of the application may not refresh a view of another owner. From PostgreSQL 17 on, `GRANT
  MAINTAIN ON "sales"."daily_sales" TO app` lets it; on 16 that privilege does not exist (R8). The guide shows it, and
  Goodb gives no `GRANT`, as for tables.
- **FR-025**: A `refresh` counts no rows. A mutation that has nothing else gives a `ValueTask` without a value, and in
  another one it adds nothing to the count.
- **FR-026**: `refresh`, `concurrently`, `view` and `materialized` stay free as names.

## What is refused

The numbers of the new ones are taken when their part is written: the next after the highest of all open branches.

| What | Where | Id | Message |
| --- | --- | --- | --- |
| `view Recent(since: Date) { … }` | build | `ORM001` | a view takes no parameters; write a query that reads the view and filters it |
| `session::tenant_id` in a view | build | new | View 'ShopRevenue' reads 'session::tenant_id', and a view takes no value of the session; a policy of what it reads holds through it, or compare it in the query that reads the view |
| `insert`, `update`, `delete` of a view | build | new | 'ShopRevenue' is a view, which is read and never written; write to the entities that it reads: sales.Sale |
| the same of an `external view` | build | the same | 'ShopRevenue' is an external view, which is read and never written |
| `for update` and the other locks over a view | build | `ORM491` | Query 'x' cannot lock rows: 'ShopRevenue' is a view; lock the rows of the entities that it reads |
| `revenue: ShopRevenue` as a reference | build | new | Reference 'revenue' targets 'ShopRevenue', a view, and no foreign key refers to one; keep the value and join the view in a query |
| `view A` reads `B`, which reads `A` | build | new | View 'A' reads itself, through B |
| a view and an entity of one name | build | `ORM013` | as for two entities, with the word of each |
| `rules` in a view that is not materialized | build | new | View 'ShopRevenue' has 'rules', which only a materialized view takes; write '@materialized' before it, or remove them |
| `check`, `policy` and the rest in the `rules` of a view | build | new | 'check' is no rule of a materialized view, which takes 'primary', 'unique' and 'index' |
| the call of a function in the `rules` of a view | build | new | The 'rules' of 'DailySales' call 'lower(name)', and those of a materialized view name its members alone; give the call a name in its 'select', and index that member |
| `@materialized` over a table with a policy | build | new | 'DailySales' is materialized and reads 'sales.Sale', which has a policy: a materialized view has no row security and would show the rows of every tenant; remove '@materialized' |
| `select s`, a nested object or a collection in a view | build | new | View 'ShopRevenue' has 'lines', which is no column: select its members, each with a name |
| `order by` in a view, without `take` or `pick` | build | new | View 'ShopRevenue' has an 'order by' that nothing keeps: order the query that reads the view, or write 'take' or 'pick' after it |
| `std::now()` in a materialized view | build | new | 'DailySales' is materialized and reads 'std::now()', which would stand still until the next 'refresh'; compare with it in the query that reads the view |
| `refresh ShopRevenue` | build | new | 'ShopRevenue' is not materialized, so its rows are always the present ones; remove the 'refresh' |
| `refresh … concurrently` without a key | build | new | 'refresh DailySales concurrently' needs a 'primary' or a 'unique' without 'where:' in the 'rules' of 'DailySales'; add one, or remove 'concurrently' |
| an `external entity` that is a view | `apply`, `status`, `baseline` | `ORM436` | "sales"."shop_revenue" is a view; write 'external view ShopRevenue' in place of 'external entity ShopRevenue' |
| the same, where the `external entity` has a `primary` | the same | `ORM436` | the text above, and: A view has no key, so in place of 'GetAsync' write 'query shop_revenue_by_shop(shop: Uuid) { from r in ShopRevenue where r.shop == shop select r }' |
| `@primary` or `rules` in an `external view` | build | new | 'ShopRevenue' is an external view, which has no key and no rules; remove '@primary', and read by 'shop' with a query that compares it |
| an `external view` that is a table, or is not there | `apply`, `status`, `baseline` | `ORM436` | "sales"."shop_revenue" is a table; write 'external entity ShopRevenue' in place of 'external view ShopRevenue'. Or: the view "sales"."shop_revenue" is not there |
| an `external view` that lets rows of a policy out | `status`, a warning | new | The external view "sales"."shop_revenue" reads "sales"."sale", which has row level security, through a view without 'security_invoker': it shows what the owner of that view may read. Its owner corrects it with 'ALTER VIEW … SET (security_invoker = true)' |
| the same, through a materialized view | `status`, a warning | the same | The external view "sales"."shop_revenue" reads "sales"."sale", which has row level security, through the materialized view "sales"."daily", which has none: it shows every row that the last refresh read |
| `@materialized` over what turns out to have row level security | `apply`; `status` says it | new | 'DailySales' is materialized and reads "sales"."sale" through 'external view ShopRevenue', and that table has row level security: it would show the rows of every tenant; remove '@materialized' |
| `adopt view` of a view that differs | `apply` | new | "sales"."shop_revenue" is not the view of the file: it has no 'security_invoker'; run 'ALTER VIEW "sales"."shop_revenue" SET (security_invoker = true)'. Or: its query is another one, with both texts |
| a view over a table with a policy, whose `security_invoker` somebody turned off | the first use in a program, `InvalidOperationException` | | The view "sales"."shop_revenue" reads a table with a policy and has no 'security_invoker', so it shows the rows of every tenant. Run 'ALTER VIEW "sales"."shop_revenue" SET (security_invoker = true)' |
| a `view` on PostgreSQL 14 or older | `apply`, `EnsureCreated` | new | A view needs PostgreSQL 15, for 'security_invoker'; this server is 14.25 |

## What a policy does through a view

The policy of `Sale` above, a role `app` that it holds, a session of tenant 1, and the view `ShopRevenue` of the owner
of the tables (R2, R4):

| The view | What `app` reads |
| --- | --- |
| with `security_invoker = true` | the shops of its tenant |
| without it | the shops of every tenant |
| without it, and the table with `FORCE ROW LEVEL SECURITY` | the shops of its tenant |
| with it, over another view that lacks it | the shops of every tenant |
| with it, and a session that sent no value | no row, and no error |

- **FR-027**: A unit over a view is a unit over each entity that the view reads, through other views too. The build
  knows them, so the statement names their policies (`PolicedTables`). So it is the same as over the tables: a session
  without values throws and does not read nothing in silence, the values travel with the statement, a session over the
  connection of the caller compares them first, and the role is checked. Today the generator looks for the table of a
  policy in the text of the SQL (`SessionRequirements`), where a unit over a view does not have it, so **nothing fails
  if this is forgotten**: the unit reads no rows, or those of every tenant.
- **FR-028**: What a view reads, directly and through others, is worked out in one place of `Goodb.Language`. The
  policies of a unit, the refusal of `@materialized`, a view that reads itself, the order of `EnsureCreated`, the replay
  and the planner all ask it.
- **FR-029**: A view reads and does nothing else, so a policy with `to:` or `for:` is asked about `select` alone.
- **FR-030**: With `security_invoker` the role that reads needs `USAGE` and `SELECT` on what the view reads, besides the
  view (R4). The guide of multi-tenancy says it.
- **FR-031**: `CREATE OR REPLACE VIEW` without the option takes `security_invoker` away and says nothing (R5). So every
  statement that Goodb writes of a view has it, `status` looks at it, and so does the program: the first use of a view
  that reads a table with a policy asks for it, once for each data source, where the tables are asked about
  (`PolicyCheck`), and refuses the view without it. The statement says which views those are (`PolicedViews`), with
  those that they are read through.
- **FR-032**: Of an `external view` the build knows nothing but the members. No unit over it is compared or refused by
  the policies of what it reads, and a session without values reads no row through it. That is what an `external entity`
  does today, and the guide says it.
- **FR-033**: SQLite isolates nothing, through a view as without one.

## What a migration writes

A view is declared whole. A renamed view is a `drop view` and a `create view`, since it holds nothing that a rename
would keep.

```goml
create view sales.ShopRevenue {
  from s in Sale
  where s.status == "paid"
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.amount) }
}
```

The first column says the part of [the plan](#the-plan) that brings the line.

| Part | The schema | `create` writes | PostgreSQL | SQLite |
| --- | --- | --- | --- | --- |
| 1 | a new view | `create view …`, after what it reads | `CREATE VIEW … WITH (security_invoker = true) AS …` | `CREATE VIEW …` |
| 1 | another query, members or name in the database | `alter view …`, whole | drops it and those that read it, makes them again | the same |
| 1 | the same query in another layout | nothing | | |
| 1 | a view that left | `drop view sales.ShopRevenue` | `DROP VIEW …` | `DROP VIEW …` |
| 1 | a member dropped, or of another type or size, that a view reads | what it writes today, and `alter view` where the text of the view changed | drops the views, changes the table, makes them again | the same |
| 1 | a member or an entity renamed | the rename as today (a person confirms it), and `alter view`, whose text names it | the same | the same |
| 1 | any other change of an entity that a view reads | what it writes today | nothing of the view: PostgreSQL lets it be (R11) | drops and makes the views again where the table is rebuilt, and leaves them where `ALTER TABLE` does it |
| 1 | a key dropped that a view groups by | what it writes today | drops the views and makes them again (R11) | the same |
| 1 | an entity dropped that a view still reads | nothing: the build has refused the view (`ORM010`) | | |
| 2 | `external view`, new or changed | `external view …`, whole | nothing | nothing |
| 2 | an `external entity` that is an `external view` now, or the other way | the new declaration, whole; it takes the place of the other | nothing | nothing |
| 2 | an `external view` that left | `drop view …`, which forgets it | nothing | nothing |
| 2 | a `view` that is an `external view` now | `external view …`; the view stays, and no migration manages it | nothing | nothing |
| 2 | an `external view` that is a `view` now | `adopt view …` | nothing is made; what is there is compared | the same |
| 3 | `@materialized` added or removed | `alter view …` | drops it as what it was, makes it as what it is | nothing, but for the text |
| 3 | only the `rules` of a materialized view | `alter view …` | `CREATE INDEX` and `DROP INDEX` alone; the rows stay | nothing |

- **FR-034**: What stands in the way is found from the files, since the replay knows what each view reads. The file says
  what changes in the schema and does not name the views that are only dropped and made again: `apply` prints them and
  `script` writes their statements, as for a rebuild of SQLite. The views that read are dropped before those that are
  read, and made in the other order. `DROP VIEW` has never a `CASCADE`: on PostgreSQL a view that no file knows stops
  the migration, with its name. SQLite drops a view that another one reads and says nothing (R14), so there the
  migration looks for such a view first and refuses with `ORM249`, as it does for a table.
- **FR-035**: Nothing of a refused migration is applied. One `without transaction` is not taken back: what it dropped
  before the failure stays dropped, so there the look for unknown views comes before the first statement. Each view is
  made again before the first `sql` block or data statement that follows, and at the latest at the end of the file.
- **FR-036**: It is one transaction, so no other connection sees the database without the view. In a migration `without
  transaction` there is such a moment, and `script` says so in a comment.
- **FR-037**: A view is never replaced (`CREATE OR REPLACE`). `DROP VIEW` loses its owner, its privileges and its
  comments (R11), so on PostgreSQL `apply` and `script` note them before the drop and give them back after it, in the
  same transaction: the privileges on the view and on the columns that it still has, with their grant options, and
  nothing that `ALTER DEFAULT PRIVILEGES` gave the new one (R17). What else somebody put on the view by hand, as a
  trigger or `security_barrier`, does not come back, and the guide says so.
- **FR-038**: `drop view` needs no `--allow-destructive`: a view holds no data, and the rows of a materialized one are
  computed again.
- **FR-039**: SQLite needs it more often. A column that a view reads is not dropped, and the table of a rebuild does not
  get its name back while a view reads the old one (R16). That is what `ORM249` refuses today for any view, and it goes
  on refusing for one that no file knows.
- **FR-040**: SQLite makes a view over a table or a function that is not there, and only the first read fails (R14). So
  after it makes one, a migration reads no rows of it (`SELECT … LIMIT 0`), and a failure is that of the migration.
- **FR-041**: A script for SQLite runs in a tool that has no functions of Goodb. There a view that calls one stops every
  rename and every dropped column of the file. So a script drops **all** the views that the files know before it changes
  a table, makes them again at the same places as `apply`, and leaves out the read of FR-040, which would fail there
  (R18).
- **FR-042**: Between two statements of a file, a view may name a member that is not there any more. At the end of the
  file each has to read what there is, or it is an error at the `view`.

One case in full. The column `status` leaves `Sale`, and the view does not filter by it any more. The file:

```goml
alter entity sales.Sale {
  drop status
}

alter view sales.ShopRevenue {
  from s in Sale
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.amount) }
}
```

PostgreSQL and SQLite, inside the transaction of the migration:

```sql
-- the owner, the privileges and the comments of the view are noted (FR-037)
DROP VIEW "sales"."shop_revenue";
ALTER TABLE "sales"."sale" DROP COLUMN "status";
CREATE VIEW "sales"."shop_revenue" ("shop", "total") WITH (security_invoker = true) AS SELECT …;
-- and given back
```

```sql
DROP VIEW "sales.shop_revenue";
ALTER TABLE "sales.sale" DROP COLUMN "status";
CREATE VIEW "sales.shop_revenue" ("shop", "total") AS SELECT …;
SELECT "shop", "total" FROM "sales.shop_revenue" LIMIT 0; -- not in a script
```

`apply` needs `--allow-destructive` for the column, as today.

- **FR-043**: `status`, `apply` and `baseline` compare the views of the files with those of the database: that each is
  there and of its kind, its columns, and on PostgreSQL its `security_invoker` and the indexes of a materialized one.
  The text is never compared with that of the catalog, which PostgreSQL writes in words of its own: PostgreSQL is made
  to write both, as for the condition of an index: from a temporary view, in a transaction that is rolled back. Where
  the role may make none, or the server is read only, that the text was not compared is a warning. Two views of one text
  had one definition there, also after a column was renamed under the first (R12). Two of different texts are the same
  where what PostgreSQL parsed of both (`pg_rewrite.ev_action`) differs in the names of the rows alone (#337): it has a
  column by its place and a table by its oid, so no alias has to be followed through a text. SQLite has the text alone.
- **FR-044**: A view that is missing, of another kind, without a column or without `security_invoker` is `Diverged`.
  Another text is a warning. `baseline` refuses one that is missing (`ORM250`), as it does for a table, and lists the
  rest. `adopt view` refuses one without `security_invoker` and one of another text.
- **FR-045**: The snapshot of the schema stays as it is. The tool reads the views from its `Sources`, as everything
  else.

## The generated C\#

For the module above, `view ShopRevenue` and this query, on both databases:

```goql
query top_shops(count: Int) {
  from r in ShopRevenue
  where r.total > 0
  order by r.total descending
  take count
  select r
}
```

The class, as that of an entity:

```csharp
// <auto-generated/>
#nullable enable

namespace Shop.Sales;

public partial class ShopRevenue
{
    /// <summary>Initializes a new <see cref="ShopRevenue"/> for `required`-init construction.</summary>
    public ShopRevenue() { }

    /// <summary>Materializes an instance from a data row (internal; used by the generated units).</summary>
    [global::System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    internal ShopRevenue(global::Goodb.Abstractions.Querying.IFieldReader reader)
    {
        this.Shop = reader.GetValue<global::System.Guid>(0);
        this.Total = reader.GetValue<decimal>(1);
    }

    public required global::System.Guid Shop { get; init; }
    public required decimal Total { get; init; }
}
```

What the runtime needs of a view is an interface of its own, in `Goodb.Abstractions`. `IEntityBinding` stays as it is,
for tables:

```csharp
using System.Collections.Generic;
using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Entities;

/// <summary>What creates a view of the schema (099). An external view has none, since nothing creates it.</summary>
public interface IViewBinding
{
    /// <summary>
    /// The DDL that creates the view, for a database that does not have it. Of a materialized view it ends with its
    /// indexes.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The DDL.</returns>
    /// <exception cref="System.NotSupportedException">The schema does not run on that database.</exception>
    string CreateViewSql(DialectId dialect);

    /// <summary>The query that returns a row when the database has the view.</summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The query.</returns>
    string ViewExistsSql(DialectId dialect);

    /// <summary>The views that this one reads, which are created before it.</summary>
    IReadOnlyList<IViewBinding> ReadsViews { get; }
}
```

- **FR-046**: `EntityBindings` gets `RegisterView(IViewBinding)` and `Views()`, beside `RegisterTable`, and the
  statement `PolicedViews` (FR-031), a list of names. There is no other public type or member.
- **FR-047**: The schema of a module comes with its tables. A module that has only views writes its `CREATE SCHEMA` in
  front of the `CREATE VIEW`, in the same text.

The binding of the example:

```csharp
// <auto-generated/>
#nullable enable

namespace Shop.Sales;

internal sealed class ShopRevenueBinding : global::Goodb.Abstractions.Entities.IViewBinding
{
    internal static readonly ShopRevenueBinding Instance = new();

    [global::System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register() => global::Goodb.Abstractions.Entities.EntityBindings.RegisterView(Instance);

    public global::System.Collections.Generic.IReadOnlyList<global::Goodb.Abstractions.Entities.IViewBinding> ReadsViews => [];

    public string CreateViewSql(global::Goodb.Abstractions.Providers.DialectId dialect) =>
        dialect switch
        {
            global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                """
                CREATE VIEW "sales"."shop_revenue" ("shop", "total") WITH (security_invoker = true) AS SELECT "s"."shop", (SELECT CASE WHEN scale("v") > "s" THEN round("v", "s") ELSE "v" END FROM (SELECT "v", CASE WHEN abs("v") < 1 THEN 28 ELSE greatest(0, 28 - length(trunc(abs("v"))::text)) END AS "s" FROM (SELECT "s"."__ga0" AS "v") AS "__value") AS "__fit") FROM (SELECT COALESCE(sum("s"."amount"), 0) AS "__ga0", "s"."shop" FROM "sales"."sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop") "s"
                """,
            global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                """
                CREATE VIEW "sales.shop_revenue" ("shop", "total") AS SELECT "s"."shop", goodb_decimal_fit(goodb_decimal_sum("s"."amount")) FROM "sales.sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop"
                """,
            _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + dialect + "."),
        };

    public string ViewExistsSql(global::Goodb.Abstractions.Providers.DialectId dialect) =>
        dialect switch
        {
            global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                """
                SELECT 1 FROM pg_catalog.pg_class WHERE oid = to_regclass('"sales"."shop_revenue"') AND relkind = 'v'
                """,
            global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                """
                SELECT 1 FROM main.sqlite_schema WHERE type = 'view' AND name = 'sales.shop_revenue' COLLATE NOCASE
                """,
            _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + dialect + "."),
        };
}
```

The unit. Over an entity without a policy it would be the same without its first line and without `PolicedTables` and
`PolicedViews`, which are those of FR-027 and FR-031:

```csharp
// <auto-generated/>
#nullable enable

namespace Shop.Sales;

public static partial class SalesQueries
{
    extension(global::Goodb.Abstractions.Sessions.ISession __session)
    {
        public global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<ShopRevenue>> TopShops(int count, global::System.Threading.CancellationToken cancellationToken = default)
        {
            __session.RequirePolicies([global::Shop.Sales.SaleBinding.Policed]);
            global::System.ArgumentOutOfRangeException.ThrowIfNegative(count, "count");
            var __statement = new global::Goodb.Abstractions.Querying.SqlStatement(
                __session.Dialect switch
                {
                    global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                        """
                        SELECT "shop", "total" FROM "sales"."shop_revenue" WHERE "total" > $1 ORDER BY "total" DESC LIMIT $2
                        """,
                    global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                        """
                        SELECT "shop", "total" FROM "sales.shop_revenue" WHERE "total" COLLATE goodb_decimal > @p1 COLLATE goodb_decimal ORDER BY "total" COLLATE goodb_decimal DESC LIMIT @p2
                        """,
                    _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + __session.Dialect + "."),
                },
                __writer =>
                {
                    __writer.Write(1, 0m);
                    __writer.Write(2, count);
                }) { PolicedTables = [global::Shop.Sales.SaleBinding.Policed], PolicedViews = ["\"sales\".\"shop_revenue\""] };
            var __query = new global::Goodb.Abstractions.Querying.CompiledQuery<ShopRevenue>(__statement, static reader => new ShopRevenue(reader));
            return __session.QueryListAsync(__query, cancellationToken);
        }
    }
}
```

The class and the unit are what the generator of `main` writes today for an `external entity` of these members, with
what this feature adds, and the SQL of the view is that of its query there. #153 has since renamed `PreparedStatement`
to `SqlStatement`, as written here, and moved the SQL of a project with two databases to a class beside the unit, which
this example does not show.

## The plan

Each part is a pull request of its own, and an issue of its own. Each has the parser, both Tree-sitter grammars, the
TextMate ones, completion, hover, the diagnostics with their pages, the guides, `llms.txt`, `docs/status.md` and
`tooling/RELEASES.md` of what it adds. A word that a later part brings is a syntax error until then, and a message names
no form that is not there yet: that of `rules` in a view says `@materialized` from part 3 on.

### Part 1: `view`, with its migrations

In the order of the work, each step green:

1. The model and the parser of `view`, its members from the `select`, and the errors of the build.
2. Values in the text of a query (FR-007), in the renderers and in no other place.
3. The class, `IViewBinding`, the units over a view with the policies of what it reads, `PolicedViews` with its question
   in `PolicyCheck`, and `EnsureCreated`.
4. `create view`, `alter view` and `drop view`: the replay, the planner, what stands in the way, the privileges that are
   given back, `apply` and `script`.
5. `status`, `apply` and `baseline` over views.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests` | the text of the class, of the binding and of a unit; every error of the build of section 1; that the SQL of queries that exist does not change by a byte |
| `Goodb.Language.Tests`, `Goodb.Parity.Tests`, `Goodb.LanguageServer.Tests` | a view that is still being written; the replay; that build and editor agree; the names |
| `Goodb.Providers.ConformanceTests` | on both: a view over a group, a `join`, `pick`, another view; `Decimal`, `DateTime`, `Uuid`, `Bool` and null compared and ordered through one; a literal of each type in its text; a reference that is followed; `EnsureCreated` twice, with a view over a view, and in a module of views alone |
| `Goodb.Provider.PostgreSql.Tests` | the table of "What a policy does through a view", line by line; a session without values throws; a role with `to:`; a session over the connection of the caller; a view whose `security_invoker` was turned off is refused, also one that another view reads |
| `Goodb.Migrations.Tests`, `Goodb.Migrations.FunctionalTests` | each line of the table of migrations that is of part 1, on both, with `apply` and with `script`; views over views; a view that no file knows stops it and nothing is applied; `security_invoker` is there after each. On PostgreSQL: the owner, the privileges, those of a column and the comments are what they were, and default privileges add nothing. On SQLite: the script in a connection without the functions of Goodb |
| the smoke tests of AOT | a view that is read |

### Part 2: `external view`

1. The declaration in the schema and in migrations, and `adopt view`.
2. What `apply`, `status` and `baseline` look for, the error for an `external entity` over a view, and the warning.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests`, `Goodb.Language.Tests`, `Goodb.Parity.Tests` | the declaration, that it is never written, the replay of a history that had an `external entity` |
| `Goodb.Migrations.FunctionalTests` | the lines of part 2 of the table of migrations. On both: one that is missing, that is a table, that lacks a column; an `external entity` over a view, with a `primary` and without, and that the query of its error is accepted. On PostgreSQL: the warning for each line of (R13), a column of another type, `adopt view` with each refusal |
| the same | names given with `@table`, `@column` and `@postgres::column_type` |
| `Goodb.Providers.ConformanceTests` | one that SQL of the test made is read as a `view` is |

### Part 3: `@materialized` and `refresh`

1. The annotation, `rules` and the refusal over a policy; the DDL, its indexes and their migrations.
2. `refresh` and `refresh … concurrently`, in a mutation and in an `atomic` block.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests`, `Goodb.Parity.Tests` | the errors, among them a policy two views away, `std::now()` and `concurrently` over a `unique` with `where:` |
| `Goodb.Providers.ConformanceTests` | on both: `refresh` after an `insert` in one mutation, in an `atomic` block, and one that rolls back; that SQLite shows the present rows and PostgreSQL the former ones until then |
| `Goodb.Provider.PostgreSql.Tests` | who reads waits for the first and not for the second; a role that is not the owner, on 16, and with `MAINTAIN` on 17 |
| `Goodb.Migrations.FunctionalTests` | one made, altered, dropped and made again under a table that changes, with its indexes and its privileges, `MAINTAIN` among them; only the `rules` changed; one over an `external view` that reads a table with row level security is refused; `@materialized` added and removed |

## What was decided, and why

The issue left these open, and the owner decided them on 2026-12-30. The numbers are those of the questions.

- **O1. A `select` of a view holds values and references** (FR-002, FR-003). A nested object, a collection and a whole
  row have no column of their own. More can be taken later without a break.
- **O2. `alter view` drops the view and makes it again** (FR-037). Replacing works only where members are added at the
  end (R11), and SQLite has no such statement: it would be a second way for one case of one database.
- **O3. The owner, the privileges and the comments come back** (FR-037). Goodb writes no grants, so without it the
  application would stop reading after a migration that touched something else. The other way was to replace the view by
  one of the same columns that reads nothing, and to replace it again after the change. That keeps the grants (R11), but
  not where the type of a column changes, so there would be two ways again.
- **O4. The file does not name the views that are only made again** (FR-034, FR-035). Which ones they are differs
  between the databases, and a file that listed them would do for one what only the other needs.
- **O5. Another text is a warning, and all else is `Diverged`** (FR-044). A new version of Goodb may write another SQL
  for the same view. `adopt view` is stricter, since the policies of the units and the refusal of FR-019 are worked out
  from the text of the files, which has to be what the database reads.
- **O6. The program looks at `security_invoker`** (FR-031). One `CREATE OR REPLACE VIEW` by hand turns it off without an
  error, and the rows of every tenant are what follows.
- **O7. `drop view` is not destructive** (FR-038).
- **O8. `@table`, `@column` and `@postgres::column_type`** (FR-001, FR-011). Without them most views that exist could
  not be declared. They are the annotations that there are.
- **O9. No `order by` that nothing keeps, and no `std::now()` in a materialized view** (FR-004, FR-020).
- **O10. `IViewBinding`, an interface of its own.** The recommendation was to add members with a default to
  `IEntityBinding`, which spares a public type. The owner chose the interface: a view would leave half of the other one
  empty, and `TableExistsSql`, which is asked only where there are foreign keys or policies to add, would have got a
  second meaning. `IEntityBinding` stays what it is, for tables.
- **O11. `apply` refuses a materialized view over row level security that the build could not see** (FR-019).
- **O12. A `refresh` gives no count** (FR-025), since PostgreSQL gives none.
- **O13. No key and no `GetAsync` at first** (FR-005, FR-014). A `primary` of a materialized view is an index and no
  more, and an `external view` declares none. Adding a key later breaks nothing. An `external entity` over a view is simply
  wrong once there is an `external view`, so its error stays, and who read by key gets the query to write.
- **O14. A script for SQLite drops all the views first** (FR-041), since the tool that runs it has no functions of
  Goodb.

## What was run

On 2026-12-30, in the images `postgres:14-alpine` (14.25), `15-alpine` (15.20), `16-alpine` (16.15), `17-alpine` (17.11)
and `18-alpine` (18.4). R1 to R5 ran on 14, 15 and 18, and R6 to R13 on 16, 17 and 18, with one result but for what is
said. SQLite is 3.54.1, that of Python in `python:3-alpine`; R14 and R16 also ran on 3.54.0, the one that the provider
brings.

| | What was run | What came |
| --- | --- | --- |
| R1 | `CREATE VIEW … WITH (security_invoker = true)` | 14: `unrecognized parameter "security_invoker"`. 15 and later: made |
| R2 | A table with a policy, two tenants; its owner makes a view without and one with the option; another role reads both with the value of tenant 1 | without: the rows of both tenants; with: those of tenant 1, and none without a value |
| R3 | A view with the option over one without it | the rows of both tenants |
| R4 | The same with `FORCE ROW LEVEL SECURITY`; the reader without `SELECT` on the table | with `FORCE`, the view without the option gave tenant 1 alone; `permission denied for table sale` through the one with it |
| R5 | `CREATE OR REPLACE VIEW` without the option over a view that had it | done, and `reloptions` is empty |
| R6 | A materialized view: `ADD PRIMARY KEY`; `REFRESH … CONCURRENTLY` with no unique index, a partial one, one of an expression, a plain one; made `WITH NO DATA` and read | `ADD CONSTRAINT cannot be performed`; refused, refused, refused, done; `has not been populated` |
| R7 | One over the table of R2, read by the other role; `ENABLE ROW LEVEL SECURITY`, a policy and `security_invoker` on it; a refresh by the owner with `FORCE` | the rows of both tenants; all three refused; with `FORCE` it kept the rows of the tenant that was set, or none |
| R8 | `REFRESH` of both kinds in one transaction, after an `INSERT` and a `SAVEPOINT`, then `ROLLBACK`; the locks; another role | both ran and saw the row, which was gone after it; `AccessExclusiveLock` and `ExclusiveLock`; 16: `must be owner`, and no privilege `maintain`; 17 and 18: `permission denied`, and done after `GRANT MAINTAIN` |
| R9 | `INSERT` and `FOR UPDATE` over a view of one table, of a group, and a materialized one; a foreign key to a view | the first writes to the table and locks its rows; the others are refused; `referenced relation … is not a table` |
| R10 | A parameter in a view | `there is no parameter $1`; SQLite: `parameters are not allowed in views` |
| R11 | Under a view: drop a column that it reads, change its type or only its size, drop the table or the key that it groups by; rename a column and the table; add a column, a check, a default, `NOT NULL`; replace the view; drop and make it; the replacement of O3 | the first five refused; the next done, and the view follows; the next done; only a column at the end is taken; the grants and the comment are gone; the grants stay |
| R12 | `pg_get_viewdef` of two views of one text, one of them temporary, and of one whose column was renamed under it beside a new one | equal |
| R13 | A recursive query over `pg_rewrite` and `pg_depend` with six kinds of views over a table with row level security | said that rows are let out for a view without the option, one with it over that one, a materialized one and one with it over that; said that they are not for one with it over the table; left out one that reads no table. Then every way of three views (with the option, without it, materialized), read by a role under the policy, on 16, 17 and 18: 23 of 27 let rows out, which are those whose view next to the table has no option and those with a materialized one anywhere. The four that hold are the views with the option next to the table, with or without it in the two over them |
| R14 | SQLite: a view over a table and over a function that are not there; a view with `goodb_*` in a connection without them | made, and `no such table` or `no such function` when read. In that connection `RENAME` and `DROP COLUMN` of a table that the view does not read failed too, and `ADD COLUMN` and `DROP VIEW` were done |
| | SQLite: drop a view that another view reads | done, and the other fails when read |
| R15 | SQLite: write to a view, index it, ask for its columns | `cannot modify … because it is a view`; `views may not be indexed`; a column that is computed has an empty type |
| R16 | SQLite: under a view, drop a column that it reads; rename one; make the table again under another name, drop the old one and rename | `error in view … after drop column`; done, and the view follows; `error in view …: no such table`, and done when the view was dropped first |
| R17 | The statements of FR-037, on 15 to 18, by a role that is a member of the owner: a view with a grant, one with its option, one on a column to `PUBLIC`, a comment on it and on a column; a materialized one with a grant, and `MAINTAIN` from 17 on; a view without any; default privileges of the role that migrates | owner, privileges and comments were equal before and after; without the statements the new views had another owner, no grant of before, and that of the default |
| R18 | SQLite, in a connection without `goodb_*`: drop two views, one over the other, then drop and rename a column of a table that they do not read, and make the views again | done; the same without the drops is in R14 |
| R19 | SQLite 3.54.0, with what `main` generates: an `external entity` with a `primary` over a view, read by `GetAsync` and by the query of FR-014 | the same row from both; the query gives no row for a key that is not there |

The C# above was compiled as it stands beside what `main` generates for `Sale`, in a copy of `main` with `IViewBinding`,
FR-046, the order of FR-010 and the question of FR-031, and ran on PostgreSQL 17.12 and on SQLite 3.54.0.
`EnsureCreated` made the view, and did nothing the second time. A session of tenant 1 read its shop, one without values
threw, and after `CREATE OR REPLACE VIEW` without the option a new data source refused the view. SQLite gave the shops
of both tenants.
