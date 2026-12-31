# Feature 099: Views (`view`, `external view`, `@materialized`, `refresh`)

**Status**: The forms are approved (#155). It is built in three parts, which land one at a time. What the issue does not
decide is in [Open](#open), and nothing of it is decided here. Where the text rests on an open point, it says so as
(O1).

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
  would (O8).
- **FR-002**: Its members are those of the `select` (O1), with their types and their `?`, in that order. The SQL names
  the columns in front of the query, so no name depends on what a database would choose.
- **FR-003**: It is read wherever an entity is read: `from`, `join`, a query in parentheses, a shape, a `stream query`,
  and another view. It has no key, so there is no `GetAsync` of it (O13).
- **FR-004**: It is never written: `insert`, `update`, `delete` and a row lock are errors of the build, also over a view
  that PostgreSQL would write through (R9).
- **FR-005**: Its values are written in the text of the SQL, as those of a check are. Neither database takes a parameter
  in a view (R10), and the literals of a query are parameters today.
- **FR-006**: On PostgreSQL it always has `security_invoker = true`, whether or not it reads a table with a policy. That
  needs PostgreSQL 15 (R1).
- **FR-007**: On SQLite a view calls the functions `goodb_*` where a query does, so another tool that opens the file
  reads the tables and not such a view: `no such function`. It also cannot rename a table or a column, or drop a column,
  of **any** table of the file while there is such a view (R14). The guide says so, and (O14) is what it means for
  `script`.
- **FR-008**: `EnsureCreated` makes the views that are missing (O10): after the tables, their foreign keys and policies,
  before the indexes, and each after the views that it reads. One that is there is left as it is, as a table is.

## 2. `external view`

```goql
external view ShopRevenue { shop: Uuid; total: Decimal }
```

| PostgreSQL | SQLite |
| --- | --- |
| nothing is made; a unit reads `"sales"."shop_revenue"` | nothing is made; a unit reads `"sales.shop_revenue"` |

- **FR-009**: It declares the members of a view that the project does not make. It is read as a `view` is and never
  written, and no migration creates, alters or drops it.
- **FR-010**: `apply`, `status` and `baseline` look for it as they do for an `external entity`: that it is there and is
  a view (materialized ones included), and each declared column with its type. A difference is `ORM436`. On SQLite a
  column that is computed has no declared type (R15), so there only its name is compared.
- **FR-011**: `status` warns when it reads a table that has row level security, directly or through other views, and one
  of the views on the way has no `security_invoker`, or is materialized. That every view on the way has it matters: one
  with it over one without it gave the rows of every tenant (R3). The question is one recursive query of the catalog
  (R13).
- **FR-012**: An `external entity` over a view is an error that says `external view`. Only the database knows that it is
  one, so the error is that of `apply`, `status` and `baseline` (`ORM436`), and not of the build. It is a **break**:
  such an entity could be written, where the database let it, and one with a `primary` loses its `GetAsync` (O13).
- **FR-013**: The history of a project that had such an `external entity` stays valid. `create` writes `external view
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

- **FR-014**: The annotation says how the result is kept. What the view is, its members and its units do not change with
  it.
- **FR-015**: On SQLite it is a plain view, whose rows are always the present ones. A program that has to see old rows
  until a `refresh` cannot be tested there, and the guide says so.
- **FR-016**: `rules` takes `primary`, `unique` and `index`, and only on a materialized view. PostgreSQL has no
  constraints on one (R6), so `primary` and `unique` are unique indexes. SQLite indexes no view (R15), so there they
  hold nothing: rows that break them are found on PostgreSQL alone.
- **FR-017**: One that reads a table with a policy is refused, also through other views. It has no row security (R7):
  what it holds is what its owner read, and everybody who may read it reads all of it.
- **FR-018**: It is made with its rows. PostgreSQL refuses to read one that was made without them (R6).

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

- **FR-019**: The first takes an `ACCESS EXCLUSIVE` lock, which stops who reads the view until the transaction ends. The
  second takes an `EXCLUSIVE` one, which lets them read, and stops another `refresh` (R8).
- **FR-020**: `concurrently` needs a `primary` or a `unique` of the view, or the build refuses it. A `unique` with
  `where:` is not enough: PostgreSQL refuses it (R6).
- **FR-021**: Both run in a transaction, in an `atomic` block and after other statements of the mutation, whose rows
  they see. A rollback brings the old rows back (R8).
- **FR-022**: The role of the application may not refresh a view of another owner. From PostgreSQL 17 on, `GRANT
  MAINTAIN ON "sales"."daily_sales" TO app` lets it; on 16 that privilege does not exist (R8). The guide shows it, and
  Goodb gives no `GRANT`, as for tables.
- **FR-023**: `refresh`, `concurrently`, `view` and `materialized` stay free as names.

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
| `@materialized` over a table with a policy | build | new | 'DailySales' is materialized and reads 'sales.Sale', which has a policy: a materialized view has no row security and would show the rows of every tenant; remove '@materialized' |
| `refresh ShopRevenue` | build | new | 'ShopRevenue' is not materialized, so its rows are always the present ones; remove the 'refresh' |
| `refresh … concurrently` without a key | build | new | 'refresh DailySales concurrently' needs a 'primary' or a 'unique' without 'where:' in the 'rules' of 'DailySales'; add one, or remove 'concurrently' |
| an `external entity` that is a view | `apply`, `status`, `baseline` | `ORM436` | "sales"."shop_revenue" is a view; write 'external view ShopRevenue' in place of 'external entity ShopRevenue' |
| an `external view` that is a table, or is not there | `apply`, `status`, `baseline` | `ORM436` | "sales"."shop_revenue" is a table; write 'external entity ShopRevenue' in place of 'external view ShopRevenue'. Or: the view "sales"."shop_revenue" is not there |
| an `external view` that lets rows of a policy out | `status`, a warning | new | The external view "sales"."shop_revenue" reads "sales"."sale", which has row level security, through a view without 'security_invoker': it shows what the owner of that view may read. Its owner corrects it with 'ALTER VIEW … SET (security_invoker = true)' |
| the same, through a materialized view | `status`, a warning | the same | The external view "sales"."shop_revenue" reads "sales"."sale", which has row level security, through the materialized view "sales"."daily", which has none: it shows every row that the last refresh read |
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

- **FR-024**: A unit over a view is a unit over each entity that the view reads, through other views too. The build
  knows them, so the statement names their policies (`PolicedTables`). So it is the same as over the tables: a session
  without values throws and does not read nothing in silence, the values travel with the statement, a session over the
  connection of the caller compares them first, and the role is checked. Today the generator looks for the table of a
  policy in the text of the SQL (`SessionRequirements`), where a unit over a view does not have it, so **nothing fails
  if this is forgotten**: the unit reads no rows, or those of every tenant.
- **FR-025**: What a view reads, directly and through others, is worked out in one place of `Goodb.Language`. The
  policies of a unit, the refusal of `@materialized`, a view that reads itself, the order of `EnsureCreated`, the replay
  and the planner all ask it.
- **FR-026**: A view reads and does nothing else, so a policy with `to:` or `for:` is asked about `select` alone.
- **FR-027**: With `security_invoker` the role that reads needs `USAGE` and `SELECT` on what the view reads, besides the
  view (R4). The guide of multi-tenancy says it.
- **FR-028**: `CREATE OR REPLACE VIEW` without the option takes `security_invoker` away and says nothing (R5). So every
  statement that Goodb writes of a view has it, and `status` looks at it. Whether the program does is (O6).
- **FR-029**: Of an `external view` the build knows nothing but the members. No unit over it is compared or refused by
  the policies of what it reads (for `apply`, see O11), and a session without values reads no row through it. That is
  what an `external entity` does today, and the guide says it.
- **FR-030**: SQLite isolates nothing, through a view as without one.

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
| 1 | another query or members | `alter view …`, whole | drops it and those that read it, makes them again (O2, O3) | the same |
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

- **FR-031**: What stands in the way is found from the files (O4), since the replay knows what each view reads. The
  views that read are dropped before those that are read, and made in the other order. `DROP VIEW` has never a
  `CASCADE`: on PostgreSQL a view that no file knows stops the migration, with its name. SQLite drops a view that
  another one reads and says nothing (R14), so there the migration looks for such a view first and refuses with
  `ORM249`, as it does for a table.
- **FR-032**: Nothing of a refused migration is applied. One `without transaction` is not taken back: what it dropped
  before the failure stays dropped, so there the look for unknown views comes before the first statement. Where in the
  file the views are made again is (O4).
- **FR-033**: It is one transaction, so no other connection sees the database without the view. In a migration
  `without transaction` there is such a moment, and `script` says so in a comment.
- **FR-034**: SQLite needs it more often. A column that a view reads is not dropped, and the table of a rebuild does not
  get its name back while a view reads the old one (R16). That is what `ORM249` refuses today for any view, and it goes
  on refusing for one that no file knows.
- **FR-035**: SQLite makes a view over a table or a function that is not there, and only the first read fails (R14). So
  after it makes one, a migration reads no rows of it (`SELECT … LIMIT 0`), and a failure is that of the migration.
- **FR-036**: Between two statements of a file, a view may name a member that is not there any more. At the end of the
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
DROP VIEW "sales"."shop_revenue";
ALTER TABLE "sales"."sale" DROP COLUMN "status";
CREATE VIEW "sales"."shop_revenue" ("shop", "total") WITH (security_invoker = true) AS SELECT …;
```

```sql
DROP VIEW "sales.shop_revenue";
ALTER TABLE "sales.sale" DROP COLUMN "status";
CREATE VIEW "sales.shop_revenue" ("shop", "total") AS SELECT …;
SELECT "shop", "total" FROM "sales.shop_revenue" LIMIT 0;
```

`apply` needs `--allow-destructive` for the column, as today.

- **FR-037**: `status`, `apply` and `baseline` compare the views of the files with those of the database: that each is
  there and of its kind, its columns, and on PostgreSQL its `security_invoker` and the indexes of a materialized one.
  The text is never compared with that of the catalog, which PostgreSQL writes in words of its own: PostgreSQL is made
  to write both, as for the condition of an index: from a temporary view, in a transaction that is rolled back. Where
  the role may make none, or the server is read only, that the text was not compared is a warning. Two views of one text
  had one definition there, also after a column was renamed under the first (R12). How grave each difference is, is
  (O5).
- **FR-038**: The snapshot of the schema stays as it is. The tool reads the views from its `Sources`, as everything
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

The class, as that of an entity (O1):

```csharp
// <auto-generated/>
#nullable enable

namespace Shop.Sales;

public partial class ShopRevenue
{
    /// <summary>Initializes a new <see cref="ShopRevenue"/> for `required`-init construction.</summary>
    public ShopRevenue() { }

    /// <summary>Materializes an instance from a data row (internal; used by the generated binding).</summary>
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

The binding. Beside `CreateViewSql`, which is new, it has the schema and the look for what is there, which that of an
`external entity` leaves empty (O10):

```csharp
// <auto-generated/>
#nullable enable

namespace Shop.Sales;

internal sealed class ShopRevenueBinding : global::Goodb.Abstractions.Entities.IEntityBinding<ShopRevenue>
{
    internal static readonly ShopRevenueBinding Instance = new();

    [global::System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register() => global::Goodb.Abstractions.Entities.EntityBindings.Register<ShopRevenue>(Instance);

    public string Schema => "sales";

    public string CreateSchemaSql(global::Goodb.Abstractions.Providers.DialectId dialect) =>
        dialect switch
        {
            global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                """
                CREATE SCHEMA IF NOT EXISTS "sales"
                """,
            global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                """

                """,
            _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + dialect + "."),
        };

    public string CreateTableSql(global::Goodb.Abstractions.Providers.DialectId dialect) => "";

    public string CreateViewSql(global::Goodb.Abstractions.Providers.DialectId dialect) =>
        dialect switch
        {
            global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                """
                CREATE VIEW "sales"."shop_revenue" ("shop", "total") WITH (security_invoker = true) AS SELECT "s"."shop", (SELECT CASE WHEN scale("v") > "s" THEN round("v", "s") ELSE "v" END FROM (SELECT "v", CASE WHEN abs("v") < 1 THEN 28 ELSE greatest(0, 28 - length(trunc(abs("v"))::text)) END AS "s" FROM (SELECT "s"."__ga0" AS "v") AS "__value") AS "__fit") FROM (SELECT COALESCE(sum("s"."amount"), 0) AS "__ga0", "s"."shop" FROM "sales"."sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop") "s"
                """,
            global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                """
                CREATE VIEW IF NOT EXISTS "sales.shop_revenue" ("shop", "total") AS SELECT "s"."shop", goodb_decimal_fit(goodb_decimal_sum("s"."amount")) FROM "sales.sale" "s" WHERE "s"."status" = 'paid' GROUP BY "s"."shop"
                """,
            _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + dialect + "."),
        };

    public string AddForeignKeysSql(global::Goodb.Abstractions.Providers.DialectId dialect) => "";

    public string TableExistsSql(global::Goodb.Abstractions.Providers.DialectId dialect) =>
        dialect switch
        {
            global::Goodb.Abstractions.Providers.DialectId.PostgreSql =>
                """
                SELECT 1 WHERE to_regclass('"sales"."shop_revenue"') IS NOT NULL
                """,
            global::Goodb.Abstractions.Providers.DialectId.Sqlite =>
                """

                """,
            _ => throw new global::System.NotSupportedException("Goodb: no SQL variant for dialect " + dialect + "."),
        };

    public ShopRevenue Materialize(global::Goodb.Abstractions.Querying.IFieldReader reader)
    {
        return new ShopRevenue(reader);
    }

    public global::Goodb.Abstractions.Querying.PreparedStatement SelectByKey(global::Goodb.Abstractions.Providers.DialectId dialect, global::Goodb.Abstractions.Entities.IEntityKey<ShopRevenue> key)
    {
        throw new global::System.NotSupportedException("Entity has no primary key.");
    }
}
```

The unit. Over an entity without a policy it would be the same without its first line and without `PolicedTables`, which
are those of `Sale` (FR-024):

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
            var __statement = new global::Goodb.Abstractions.Querying.PreparedStatement(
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
                }) { PolicedTables = [global::Shop.Sales.SaleBinding.Policed] };
            var __query = new global::Goodb.Abstractions.Querying.CompiledQuery<ShopRevenue>(__statement, static reader => new ShopRevenue(reader));
            return __session.QueryListAsync(__query, cancellationToken);
        }
    }
}
```

This is what the generator of `main` writes today for an `external entity` of these members and for the query of the
view, with what this feature adds. #153 changes where the SQL stands and the name of `PreparedStatement`; what is
written here follows it if it lands first.

## The plan

Each part is a pull request of its own, and an issue of its own. Each has the parser, both Tree-sitter grammars, the
TextMate ones, completion, hover, the diagnostics with their pages, the guides, `llms.txt`, `docs/status.md` and
`tooling/RELEASES.md` of what it adds. A word that a later part brings is a syntax error until then, and a message names
no form that is not there yet: that of `rules` in a view says `@materialized` from part 3 on.

### Part 1: `view`, with its migrations

In the order of the work, each step green:

1. The model and the parser of `view`, its members from the `select`, and the errors of the build.
2. Values in the text of a query (FR-005), in the renderers and in no other place.
3. The class, the binding, the units over a view with the policies of what it reads, and `EnsureCreated`.
4. `create view`, `alter view` and `drop view`: the replay, the planner, what stands in the way, `apply` and `script`.
5. `status`, `apply` and `baseline` over views.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests` | the text of the class, of the binding and of a unit; every error of the build of section 1; that the SQL of queries that exist does not change by a byte |
| `Goodb.Language.Tests`, `Goodb.Parity.Tests`, `Goodb.LanguageServer.Tests` | a view that is still being written; the replay; that build and editor agree; the names |
| `Goodb.Providers.ConformanceTests` | on both: a view over a group, a `join`, `pick`, another view; `Decimal`, `DateTime`, `Uuid`, `Bool` and null compared and ordered through one; a literal of each type in its text; `EnsureCreated` twice |
| `Goodb.Provider.PostgreSql.Tests` | the table of "What a policy does through a view", line by line; a session without values throws; a role with `to:`; a session over the connection of the caller |
| `Goodb.Migrations.Tests`, `Goodb.Migrations.FunctionalTests` | each line of the table of migrations that is of part 1, on both, with `apply` and with `script`; views over views; a view that no file knows stops it and nothing is applied; `security_invoker` is there after each |
| the smoke tests of AOT | a view that is read |

### Part 2: `external view`

1. The declaration in the schema and in migrations, and `adopt view`.
2. What `apply`, `status` and `baseline` look for, the error for an `external entity` over a view, and the warning.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests`, `Goodb.Language.Tests`, `Goodb.Parity.Tests` | the declaration, that it is never written, the replay of a history that had an `external entity` |
| `Goodb.Migrations.FunctionalTests` | the lines of part 2 of the table of migrations. On both: one that is missing, that is a table, that lacks a column; an `external entity` over a view. On PostgreSQL: the warning for each line of (R13), a column of another type, `adopt view` |
| `Goodb.Providers.ConformanceTests` | one that SQL of the test made is read as a `view` is |

### Part 3: `@materialized` and `refresh`

1. The annotation, `rules` and the refusal over a policy; the DDL, its indexes and their migrations.
2. `refresh` and `refresh … concurrently`, in a mutation and in an `atomic` block.

| Tests | Prove |
| --- | --- |
| `Goodb.SourceGeneration.Tests`, `Goodb.Parity.Tests` | the errors, among them a policy two views away and `concurrently` over a `unique` with `where:` |
| `Goodb.Providers.ConformanceTests` | on both: `refresh` after an `insert` in one mutation, in an `atomic` block, and one that rolls back; that SQLite shows the present rows and PostgreSQL the former ones until then |
| `Goodb.Provider.PostgreSql.Tests` | who reads waits for the first and not for the second; a role that is not the owner, on 16, and with `MAINTAIN` on 17 |
| `Goodb.Migrations.FunctionalTests` | one made, altered, dropped and made again under a table that changes, with its indexes; only the `rules` changed; `@materialized` added and removed |

## Open

None of this is decided. Each has what the issue says of it, and a recommendation.

- **O1. What a `select` of a view may hold.** The issue says that its members are those of the `select`. A nested
  object, a collection and a whole row (`select s`) have no column of their own. *Recommendation*: only `select { … }`
  of values and references at first, each with a name; the rest is an error of the build that says to write the members.
  A reference is then a member of the view that a query may follow (`r.shop.name`), as the column holds its key; if that
  costs too much in part 1, its key alone.
- **O2. `alter view`: drop and make again, or `CREATE OR REPLACE`.** The issue gives the reason to drop: replacing takes
  no column out. Replacing does work where members are only added at the end (R11), and keeps the grants.
  *Recommendation*: always drop and make again, one way for both databases, together with O3.
- **O3. The grants of a view that is made again.** `DROP VIEW` loses its `GRANT`s and its comment (R11), and Goodb
  writes no grants, so the application would stop reading after a migration that touched something else. The defaults of
  `ALTER DEFAULT PRIVILEGES` come back by themselves, and others do not. *Recommendation*: `apply` and `script` read the
  privileges, the owner and the comment before the drop and give them back in the same transaction. The other way is to
  replace the view by one of the same columns that reads nothing, change the table, and replace it again: it kept the
  grants (R11), but not where the type of a column of the view changes, so there would be two ways.
- **O4. Whether the file says the views that are only dropped and made again.** *Recommendation*: no. The file says what
  changes in the schema; `apply` prints and `script` writes the statements, as for a rebuild of SQLite and for `FORCE`
  ([082](../082-forced-policies/spec.md)). The set differs between the databases, and a file that listed it would do for
  one what only the other needs. Each view is made again before the first `sql` block or data statement that follows,
  and at the latest at the end of the file, so that what reads it finds it.
- **O5. How grave a difference is.** *Recommendation*: `Diverged` for a view that is missing, of another kind, without a
  column, or without `security_invoker`; a warning for another text, since a new version of Goodb may write another SQL
  for the same view. `baseline` refuses (`ORM250`) one that is missing, as it does for a table, and lists the rest.
  `adopt view` refuses one without `security_invoker`, and shows the `ALTER VIEW`, and one of another text: the policies
  of its units and the refusal of FR-017 are worked out from the text of the files, which would not be what the database
  reads.
- **O6. Whether the program looks at `security_invoker`.** Somebody who runs `CREATE OR REPLACE VIEW` by hand turns it
  off and sees no error (R5). *Recommendation*: yes, where the view reads a table with a policy, with the question that
  is asked once for each table of a data source (`PolicyCheck`). It refuses as it does for a table without its policy.
  The statement then has to say which views it reads that reach a policy, besides the tables, since `PolicyCheck` gets
  nothing else: that is one more member of the public statement, which the generator fills from FR-025.
- **O7. `--allow-destructive` for `drop view`.** A view holds no data, and the rows of a materialized one can be
  computed again. *Recommendation*: not needed.
- **O8. Names in the database.** The issue gives none for a view. *Recommendation*: `@table("…")` before a `view` and an
  `external view`, and `@column("…")` and `@postgres::column_type("…")` on the members of an external one, as for an
  `external entity`; without them the second part cannot read most views that exist. No new annotation.
- **O9. `order by` and `std::now()` in a view.** No database promises the order of a view to who reads it. `std::now()`
  in a view is the time of the read, and in a materialized one that of the refresh on PostgreSQL and of the read on
  SQLite. *Recommendation*: refuse `order by` where neither `take` nor `pick` follows it; take `std::now()` in a view
  and refuse it in a materialized one.
- **O10. What the runtime gets.** `EnsureCreated` finds everything through `IEntityBinding`, which is public. A view
  would leave half of that interface empty, and `TableExistsSql`, which `EnsureCreated` asks today only where there are
  foreign keys or policies to add, would be asked for every view on PostgreSQL, which has no `CREATE VIEW IF NOT
  EXISTS`. There are two ways: members with a default (`CreateViewSql(dialect)`, empty, and the bindings of the views
  that it reads, none), or an interface of its own, `IViewBinding`, with these and the look for the view.
  *Recommendation*: the members, as the issue names no public type, with the documentation of `TableExistsSql` changed.
  The second is cleaner, and is one public type more.
- **O11. A materialized view over what the build cannot see**: an `external view` or an `external entity`, whose table
  may have a policy that no file says. *Recommendation*: the build takes it, and `apply` refuses it where the question
  of FR-011 finds row level security under it, with `status` saying the same afterwards.
- **O12. What a mutation with only a `refresh` gives.** PostgreSQL counts no rows. *Recommendation*: a `ValueTask`
  without a value, and no part in a count of the mutation.
- **O13. A key.** `primary(shop)` of a materialized view could give `DailySalesKey` and `GetAsync`, and so could a key
  that an `external view` declares, which is what who had an `external entity` over a view loses. *Recommendation*:
  neither at first. Adding it later breaks nothing. The break is in `tooling/RELEASES.md`, with the query to write
  instead.
- **O14. `script` for SQLite.** `apply` has the functions of Goodb on its connection. A script runs in a tool that has
  none, and there a view that calls one stops every rename and every dropped column of the file, also of tables that it
  does not read (R14). *Recommendation*: a script that changes a table drops first all the views that the files know,
  makes them again at the end, and leaves out the read of FR-035, which would fail there.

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
| R13 | A recursive query over `pg_rewrite` and `pg_depend` with six kinds of views over a table with row level security | said that rows are let out for a view without the option, one with it over that one, a materialized one and one with it over that; said that they are not for one with it over the table; left out one that reads no table |
| R14 | SQLite: a view over a table and over a function that are not there; a view with `goodb_*` in a connection without them | made, and `no such table` or `no such function` when read. In that connection `RENAME` and `DROP COLUMN` of a table that the view does not read failed too, and `ADD COLUMN` and `DROP VIEW` were done |
| | SQLite: drop a view that another view reads | done, and the other fails when read |
| R15 | SQLite: write to a view, index it, ask for its columns | `cannot modify … because it is a view`; `views may not be indexed`; a column that is computed has an empty type |
| R16 | SQLite: under a view, drop a column that it reads; rename one; make the table again under another name, drop the old one and rename | `error in view … after drop column`; done, and the view follows; `error in view …: no such table`, and done when the view was dropped first |

The C# above was compiled as it stands beside what `main` generates for `Sale`, and ran on PostgreSQL 17 and on SQLite:
the views were made with its `CreateViewSql`, a session of tenant 1 read its shop, one without values threw, and SQLite
gave the shops of both.
