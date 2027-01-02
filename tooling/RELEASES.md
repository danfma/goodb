# GoodbQL Tooling Releases

## Unreleased

### Language — `@default` is filled by the database (125, #438)

- **Breaking for a table that Goodb did not make**: an `insert` that leaves out a member with `@default`, or a collection in a column, now leaves the column
  out, and the `DEFAULT` of the table fills it. It wrote the value of the schema before. Where the table has no such `DEFAULT`, a required column
  fails (`23502`) and **an optional one stays empty, with no error**. A table that Goodb made has every one of them.
- **Before you update the packages of the application**, with the new command line:
  1. run `goodb migration status` against each database. It says each column of a managed table without the `DEFAULT` of the schema, or with another one (`ORM645`), and warns where the table of an `external entity` has another `DEFAULT` (`ORM436` refuses a missing one);
  2. run the `ALTER TABLE … ALTER COLUMN … SET DEFAULT …` that it prints, which changes no row and may run while the old version writes. On SQLite, write the
     table again as it says. Where the default of the table is the right one, change the schema;
  3. run `status` again, and then update. If you use no migrations, compare the `DEFAULT` of each table by hand, or with `\d` in `psql`.
- A role may now have rights by column, as `GRANT INSERT (id, what)`: nobody can write a `created_at` of their own, and the `insert` no longer fails with
  `42501`. A table with another default gives the row its own, and `returning` and a `with` read it from the row.
- Goodb still writes `@default(session.x)`, the first version of `@concurrency`, the place in a `List` with an `index`, the default of a key of one whole number on
  SQLite, and a default that the statement has to know before the row is there, as one in the key of `matched by` with `else keep`.
- A default that calls a function is called by the table, once for each row as before. The role that inserts needs `EXECUTE` of it, as before.
- `apply` and `baseline` say the same differences and do not stop for them, and `status --strict` fails. A default is compared by its value, so `CURRENT_TIMESTAMP` is
  `now()` on PostgreSQL. No function of yours is called for it.
- The XML documentation of a mutation names these members under "Filled by the database".
- A history with a `declare { … } run { … }` block that created or altered a column without its `DEFAULT`, followed by an `insert` in a migration that leaves the member out, now leaves the column to the table: on a new database an optional column gets `NULL` instead of the declared default, and a required column fails with `23502`. If the history is not applied yet, add the `DEFAULT` inside `run { … }` and run `goodb migration lock`; if it is already applied elsewhere, add a new migration with `SET DEFAULT` (or a table rebuild on SQLite) and an `update` of the rows.
- The SQL of a data statement changed with it. `goodb migration mark --converted` says so of a file with such an `insert`, and takes it with `--accept`.

### Language — a `join` follows a reference or a collection (120, #459)

- `join o in j.owner`, `left join b in j.backup` and `join l in o.lines` need no `on`: the relation says how the rows are joined, a key of several
  members too. `on` is then for what the relation does not say, as in `left join l in o.lines on l.quantity > 1`. The path may go through references, as in
  `join c in j.owner.company`.
- After `join o in j.owner`, what reads `j.owner` reads the row of `o`, and the table is joined once. It was joined twice.
- **Breaking**: an `on` that says a relation again is `ORM711`, and the message has the line to write. Where an `on` compares a part of the
  key alone, or two references would say the same, nothing changes.
- **To convert**: `dotnet run --file tooling/convert-annotations/convert-annotations.cs -- --join-paths <files>` writes the path in `.goql` files, in C# and
  in Markdown, with the entities of the project. It leaves what it cannot tell, as a reference that a view has or an entity of another project, and `ORM711` says what
  to write there. The SQL is the same but for the order of the two sides of `=`, and a `JOIN` less where there were two.
- A view that is converted has another text, so the next `migration create` writes an `alter view` for it. The `.goml` files that you have stay as they are, and
  no `on` of theirs is an error.

### Language — **Breaking**: a lock says what the row is for (121, #426)

- `for update` and the other three are written as `lock <row> to delete`, `to update`, `to read` or `to keep`, a line for each row. The old
  form is `ORM105`, which has the new lines filled in. The SQL is the same:

  | Before | Now |
  | --- | --- |
  | `for update` | `lock j to delete` |
  | `for no key update` | `lock j to update` |
  | `for share` | `lock j to read` |
  | `for key share` | `lock j to keep` |
  | `for update of j, o skip locked` | `lock j to delete skip locked` and `lock o to delete skip locked` |

- **Each row has its own lock**, and may be named by a path: `lock j to update skip locked` with `lock j.owner to keep skip locked` takes a job and
  keeps its owner, so two workers take two jobs of one owner at the same time.
- A row that is locked twice and an optional reference are `ORM493`. Two rows of `join` that are held to one key are one row too, which `of`
  did not tell: delete one of the lines that the converter writes.
- The converter keeps each lock as it was. Most queues that say `for update` only update the row, and do better with `to update`, which
  does not make an insert that refers to the row wait. Change those by hand.
- `update … take … skip locked` stays as it is.
- Both grammars, the Zed extension and the Orca plugin (0.2.7) read the new form.

### Language — an instant takes `seconds(n)`, `minutes(n)` and `hours(n)` (126, #425)

- `l.until + minutes(by)`, `l.until < now() - seconds(30)` and `set { l.until += hours(1) }` were `ORM065`. They give a `DateTime` from a
  `DateTime` and a `LocalDateTime` from a `LocalDateTime`, exact to the microsecond and the same on both databases. `n` is an `Int` or a
  `Short`, and may come from a parameter or the row. A `check`, a computed member and an index over one take it too.
- The index of `until` serves `l.until < now() - seconds(30)`, and not `l.until + seconds(30) < now()`.
  [The guide](../docs/guides/queries.md#hours-minutes-and-seconds-of-an-instant) has the rest.
- A duration is no value: no member, parameter or `let` holds one. There is no `days(n)`, since a day of a place may have 23 or 25 hours.
- **A module that declares a function `seconds`, `minutes` or `hours`** keeps it: it comes first, and `std.minutes(n)` is that of the
  language. What an earlier migration made with the one of the language stays as it is when a later one declares the function.
- **Break**: a computed member named `seconds`, `minutes` or `hours` of an `Int`, of a `Short` or of a scalar of one, as
  `extension Int { hours { this / 60 } }`, is `ORM371`: a name is a function or a member, and never both. Give it another name, as
  `in_hours`, and read that (`t.length.in_hours`). A member of a row, as `extension Task { hours { this.length / 60 } }`, keeps its name.
- SQLite computes with `goodb_add_seconds`, which the provider registers. Another tool that writes to a table with such a `check` needs it.

### Converter — plain SQL inside C# and Markdown is left as it is (#471)

- `convert-annotations --one-row` wrote `one` in plain SQL too, as in `"delete from item where id = @id returning id"`, and in a sentence
  with the same words. It said nothing, and the statement failed when it ran: `column "one" does not exist`. If you ran it over C# files,
  look for `returning one` in their SQL.
- In a string of C#, a span of code, and a block of a page that names no language, it converts only what SQL does not have:
  `delete Item i …`, with no `from`, and `update Item i … set { … }`. A type in `PascalCase` and a name of the row are needed in both. `.goql`
  files, and the blocks of a page that say `goql`, are converted as before.
- A statement that may be either, as `$"update Item i set {values} returning i"`, is left, listed with its file and line, and the exit
  code is 1.
- Without an option, the converter wrote `session::text`, which in SQL casts a column with the name `session`, as `session.text`, and
  `i.Length`, a column in `select i.Length from "Item" i`, as `length(i)`. Such a text is left and listed
  now where the rest of it is SQL. A piece that says no more, as `"select session::text, " + …`, cannot be told from GoodbQL and is still
  written anew: look at it by hand if a column of yours has the name `session`.

### Language — one `session` for the modules of a schema (123, #421)

- `common.session.tenant_id` reads the value that module `common` declares, in a policy, a `@default` and a unit of any module. So the
  tenant is declared once, with a trait that every module extends, and a session is opened with one record. A module that
  declares no value has no record. Editors offer the values after `common.session.`.
- **Breaking**: `session.x` in a `trait` or an `abstract entity` is the value of the module that **wrote** it. It was that of the module of
  the entity that extends it, and `ORM356` where that had none. Nothing changes for a trait that is extended in its own module.
- **Look at your traits before you update.** Where a module extends a trait of another one and both declare the name, the policy and the
  default now read the setting of the module of the trait, and the text is the same. `goodb migration create` shows the policy, as a comment for
  you to decide. A session that holds only the record of the other module is refused before anything is sent, and shows no row of another tenant.
  - If each module gave `session tenant_id: Uuid` the same value, delete those of the modules that extend, and open the session with
    the record of the module of the trait. If all had one `@setting`, leave it there: the policies of the database stay as they
    are, and `create` says so.
  - If the two are two values, write the policy in the entity, as `postgres::policy(tenant_id == session.tenant_id)`, in place of the trait.
- A `.goml` file writes the module of such a value, and `goodb migration create` makes the module, which in PostgreSQL is a schema with no
  table where it has only a `session`. Files that you have mean what they meant.
- `rename entity a.E to b.E` where `b` does not declare a value that `E` reads goes on with that of `a`. It was an error.
- A table whose policies read values of two modules asks the session for both records. `PolicedTable` has `OtherValues` for it.

### Language — a computed member that the table keeps (116, #410)

- `@stored` after the name of a computed member, or after its type, makes it a column that the database computes:

  ```goql
  extension Payment {
    moment @stored { this.paid_at ?? this.created_at }
  }
  ```

  ```sql
  "moment" timestamp with time zone GENERATED ALWAYS AS (COALESCE("paid_at", "created_at")) STORED NOT NULL
  ```

  It is the same member, and no unit changes with it or without it. What reads the member reads the column, `include:` of an index
  takes it, and nobody writes it. Under a policy PostgreSQL searches an index over a column, as `index(tenant_id, moment)`, and not
  one over what the body computes.
- The body is one that an index over a computed member takes. It is of an entity, an `abstract entity` or a `trait` whose tables are of
  the module of the extension. Elsewhere, and for what a database cannot keep, it is the new error `ORM710`: on PostgreSQL also over a
  `@postgres::column_type` that is not that of the column, as `citext`, or `text` of a `Uuid`.
- **Migrations**: `add moment: DateTime @stored(paid_at ?? created_at)`, `alter` for another body, `drop`, `rename`, and `adopt` for a
  column that the database has. `create` writes them, and says that `add` and `alter` write the table again and lock it meanwhile.
  `status` and `baseline` compare what the database computes. A column that is `VIRTUAL` is not taken for one.
- A schema without `@stored` has the same SQL, C# and migrations as before.

### Completion — the collections beyond a required reference (#410)

- Completion in a query in parentheses offers the collections beyond a required reference too, as `i.owner.items`.

### Fixed — a line of an `extension` that begins with no name ends the reading of it (#410)

- A line inside `extension X { … }` that began with anything but a name, as `@stored` before the name of its member or a `(`, was read
  again and again: the build, and the editor while such a line was being written, took memory until there was none. It is one error at
  that line now, and the lines after it are read.

### Provider of PostgreSQL — a session over your own connection makes no round trip of its own (067, #433)

- `GoodbPostgres.CreateSession(connection, transaction, values)` asked the server whether your transaction has the values of the
  session before **each** statement, and whether the policies hold the role before the first one over **each** table, one round trip
  each. Both questions now travel in front of the statement, in its batch, so a statement costs the round trip that it costs by hand.
- The exceptions and their texts are the same, no statement runs when an answer is no, and your transaction goes on as before. A new text
  says that a policy was repaired by somebody else while the call was refused: run the statement again.
- A server that logs the parameters of its statements now logs the values of the session with the comparison, where it logged only the names of
  the settings. It logs them with your own `set_config` too. A refusal is an error in that log now, with the marker `goodb:setting:` or
  `goodb:held:` and a position, and with the parameters where `log_parameter_max_length_on_error` is not `0`.
- In a transaction that the session itself began on your connection, a role that is not let through no longer fails the transaction in
  the database. Goodb still does not commit it.

### Sessions — a transaction with an isolation level, and for reading alone (119, #424)

- `session.BeginTransactionAsync(new SessionTransactionOptions { Isolation = IsolationLevel.RepeatableRead, IsReadOnly = true })`
  reads several queries of one moment. Before, the application had to open the transaction with the driver and make a session over it.
- `Isolation` is `ReadCommitted`, `RepeatableRead` or `Serializable`, and any other is an `ArgumentException`. A transaction of SQLite is
  serializable, which meets each. A conflict is the exception of the driver (`40001`), and nothing is tried again.
- `IsReadOnly` has the database refuse every write, with one round trip on PostgreSQL. On SQLite such a transaction does not take
  the write lock, and begins while another session writes.
- Without options nothing changes. `JoinOrBeginTransactionAsync` takes none, and neither does a session over a transaction of the
  application.
- **Who wraps `ISession` or writes a provider** has a member more to forward: `ISession.BeginTransactionAsync` and
  `IDbSession.BeginAsync`, each with the options.

### Language — an `order by` over an optional member uses the usual index where the `where` shows that it is there (#441)

- On PostgreSQL the SQL says `NULLS FIRST` or `NULLS LAST` for a key that may be missing, which an index in the usual order does not serve. It
  no longer says so where every row has to pass a comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`), an `in` or an `is not null` over that very member, as in
  `where p.shop_id == shop && p.published_at >= since order by p.published_at descending`. `index(shop_id, published_at desc)` then gives a page
  row by row. The rows and their order are the same, and so is the SQL of SQLite.
- **Before you update, look at your indexes.** The guide advised to make an index by hand with `NULLS FIRST`. If you did so, and the `where` of
  the query shows that the member is there, that index no longer serves the query after the update, and PostgreSQL sorts the rows. Make the
  usual index first, which `index(…)` declares, apply its migration, and only then update.
- The index made by hand still serves a query that keeps the rows without a value. If you have queries of both forms, you need both
  indexes. If you have only the first form, drop the one made by hand after the update.
  [The guide](../docs/guides/queries.md#order) says which index serves which query.

### Fixed — SQL of your own on PostgreSQL binds each parameter by its number (#429)

- `parameters.Write(2, …)` before `parameters.Write(1, …)` exchanged the two values on PostgreSQL, and nothing said so: the number was not read,
  and the order of the calls was. It is the number that says now, as on SQLite and as the guide has it. What Goodb generates always wrote in
  order. Look at your calls of `SqlStatement` with two parameters or more: one whose numbers are not in order, and that gave what you
  wanted, has its numbers wrong.

### Language — the rows of a group take no name of another source (#432)

- **Breaking**: after `from a in Loan join b in Loan … group a by … into g`, `count(from b in g where …)` is `ORM617`. It was built and read the
  rows of `a`, which `g` holds, under the name of `b`. So is the name of a `let` from before the group, and every name from before after
  `group { … }`, which makes a row that is none of them. The name of the row that was grouped stays, as in `from a in g`. No SQL changes.
- **To convert**: give the row a new name, as in `from x in g`, if the rows of `a` are what you want. If you meant `b`, the query was wrong: group
  what you need of both, as in `group { a.pages; b?.returned_at } by … into g`.
- A view of a `.goml` file that does it is refused too (`ORM236`), also in a file that a database already ran, and `apply` and `status` stop at it. Give the
  row a new name in that file, run `goodb migration lock`, and record it again on each database that ran it, before any `apply`, with
  `goodb migration mark --converted`. The SQL of the view is the same with the new name, and nothing runs.
- `ORM617` for a name that is read after the group no longer leads to `from b in g` where `g` holds no row of `b`. It shows the shape.

### Language — three errors lead to the correction (#434)

- The codes are the same, and what is refused too. `x.tags = ["a"]` in a mutation is still `ORM001`, and tells to declare a parameter and to assign it.
  In a data statement of a `.goml` file, which takes no parameter, it tells to write one value in each `update`, or a `sql` block.
- `m.name == m.nick ?? other` is `ORM065`, which says that `==` is read before `??` and writes `m.name == (m.nick ?? other)`.
- `ORM491` for `any(…)` in the `where` of a query that locks says that there is a query in its `where`, in place of an aggregate.

### Language — what a condition has shown to be there is read as there (#423)

- A `Type?` parameter is compared and searched for (`==`, `<`, `in`, `like`, `contains`, `map[p]`) where a condition has shown that it is
  there: on the right of `p is not null && …` and `p is null || …`, and in the value of a `? :` that the same test leaves it in, through
  parentheses, chains and `!`. It was `ORM065`, or `ORM061` with `= null`. So a `select`, an `order by`, the `where` of an `update` or a
  `delete`, and `else update if` take it, which have no `when`.
- `p is not null` at the top of a `where` is no longer `ORM071` where a condition after it reads `p`. Alone it still is.
- `when` stays the form that leaves a filter of a query out. `p is null || …` keeps the same rows and leaves the filter in the SQL, and
  `p is not null && …` keeps no row without a value.
- **Breaking**: a value that is always there is no longer optional in C#: `x = p is not null ? p : 0` was `int?` and is `int`. So is what a
  function with a body gives by asking first for its own `Type?` parameter, whatever the call gives it. Take `.Value`, `.HasValue` and
  `?? …` off it in C#. In GoodbQL a `??` after it is still taken. Its SQL no longer provides for a NULL that
  cannot be: where it goes in an `order by`, and the one that a `count` of distinct values counts. The rows are the same.
- The message of `ORM065` shows both forms, and no longer advises `when` in a mutation, which has none.

### Language — `returning` takes of a reference what the row holds (#418)

- `returning o.shop` gives the key of the reference, as `ShopKey`, and `returning o.shop.id` one member of it, alone, in `{ … }`, after `one`
  and in a `with`. The names and types are those of a `select` of the same: `ShopKey?` of an optional one, the type of its key for a reference
  `by` another one, and each part of a key of several, also one that is `shared`. Only `returning o` gave them before.
- What needs the other row, as `o.shop.name`, is `ORM065`, which says that a query reads it. `o.shop.id` was `ORM020` of a "leading-dot
  member", which it is not, and `o.shop` an unknown member. That message is of a dot with nothing before it alone now, in a query too.
- `{ o.shop.id; o.id }` has two members `Id` in C# and is `ORM028`, as in a `select`. Return `o.shop`.

### Language — one row at most, by `select one` and `returning one` (114, #403)

- **Breaking**: `returning` of an `update … where` and of a `delete` gives every row that changed, as `IReadOnlyList<T>`. It gave the first
  that the database sent, and nothing said so. `returning one u` gives the row or `null`, as `User?`. In a `with`, which holds one
  value, an `update` or a `delete` needs `returning one` (`ORM045`).
- `select one u` gives `ValueTask<User?>` in place of a list, with the SQL that the query had. Also in parentheses in a `select`, as in
  `last = (from o in c.orders order by o.day descending take 1 select one { o.id; o.total })`.
- The build proves that it is one row at most: the condition gives every member of the primary key or of a `unique` a value that is not of
  the same row, or there is a `take 1` with a number. Without a proof it is `ORM707`, which says what to write. `ORM708` is a `one`
  where the unit already says how many rows it gives, and `ORM709` one that is also the name of a row or a value. `ORM150` is of `one`
  alone now. No query without the word changes.
- **To convert**: `convert-annotations --one-row <files>` writes `one` in the `returning` of each `update … where` and `delete` of `.goql`
  files, and of GoodbQL inside C# and Markdown. Run it once, and only over files of before: a `returning` without the word is right today and means every row. Where the
  condition is by no key, `ORM707` says so at the word: take it out to have all the rows, or add what proves it.
- The Tree-sitter and TextMate grammars color the word, and completion offers it where it may stand.

### Migrations — a reference that stays takes the wider key of an external entity by your SQL (#299)

- When the key of an `external entity` became wider, as from `Int` to `Long`, a reference to it that stays kept an `integer` column, while the
  migrations said `bigint`. Neither `create`, `apply` nor `status` told. The same held for an adopted entity, for one that becomes
  external, and for a reference to an entity whose own key holds a reference to the external one.
- `create` writes a `declare` for it now, with a `todo` for your SQL and a list of the columns and their new types. A project on SQLite alone
  is asked for nothing from `Int` to `Long`, as both are one type there.
- A file that is there already stays as it is, and its columns too. If a key of an external entity became wider in one, compare the type of
  the columns that refer to it, and widen them in a `sql` block.
- `create` no longer splits in two, or refuses, a migration in which a reference to an external entity leaves while the key of that
  entity only follows a key of the project that becomes wider, nor one from `Int` to `Long` on SQLite alone.
- A reference that leaves with the `postgres::policy` that reads it is a comment of the file, as before. Where the key of an external entity
  changes in the same migration, the comments stand **before** the external entity now: who followed them where they stood kept the reference with
  the type of the new key, over a column of the one before.

### Migrations — `ORM645` makes a unique index that is there the constraint (#430)

- On PostgreSQL, where a `unique` is missing and the table has a unique index over its columns that no constraint owns, `status`, `apply` and
  `baseline` gave an `ADD CONSTRAINT … UNIQUE (…)` that failed with `42P07` if the index had the declared name, and else left two indexes.
  The statement is `ADD CONSTRAINT … UNIQUE USING INDEX …` now, which builds nothing again. If the index has another name, the message
  says that PostgreSQL renames it.
- An index that is not what the constraint would make is not suggested. Where it, or anything else, holds the name of the constraint, the
  message says what it is, as the statement fails until the name is free.
- SQLite takes a unique index for the constraint, and its messages are as they were.

### Migrations — a value that was a relation for a moment takes no smaller size unseen (#363)

- A file written by hand could give a member a smaller size over a column that `@postgres::column_type("text")` fixes, when the member was a
  relation for a moment in the same file, as in `restore room: Hall?; alter room: String(5)? …` over a key of `String(20)`. SQLite then
  refused the longer rows, and PostgreSQL kept them under a member that says 5. It is `ORM255` now, as without the relation: write it with `declare`.
- The size is held to the key of the entity that the member refers to, where that is there. A relation to an entity that comes later says no size,
  so such a file is taken as before.
- A file that a database already ran is refused too if it does this, and `apply` and `status` stop at it. To go on:
  1. Write in that file the size that the key has, as `String(20)`, and run `goodb migration lock`.
  2. Record it again on each database that ran it, before any `apply`. On PostgreSQL the SQL of the file is the same, so run
     `goodb migration mark --converted`. On SQLite the `CHECK` is another one: the command shows the two, and takes the file by its
     name, `goodb migration mark --converted --accept <name>`. Nothing of the tables changes.
  3. Run `goodb migration create`, which writes a `declare` that makes the member smaller. Its SQL says what becomes of the longer values, as an
     `UPDATE` on PostgreSQL. On SQLite a database that ran the file has the smaller `CHECK` already, and a new one the larger, so take away the
     constraint and add it: `ALTER TABLE "app.booking" DROP CONSTRAINT "booking_room_size"`, and then `ADD CONSTRAINT` with the new size.

### Migrations — a collection with a table that becomes an entity keeps its rows (#417)

- The `todo` that `create` leaves where an entity takes the table of a collection gives the `declare` that keeps the rows, with no copy,
  and leads to the guide of migrations, which has the whole file. Before, it offered only to drop the table or to take another name.

### Migrations — `status` warns of a table with row level security and no policy (#465)

- On PostgreSQL `status` and `baseline`, and `apply` once it ran, warn of a table of an entity or of a collection that has row level
  security enabled while neither the schema nor the database has a policy for it, as a `DROP POLICY` by hand leaves it. A role that does not
  own it reads none of its rows, and nothing said so. Nothing is run for it, and a table whose policy comes with a pending migration is not told of.
- **`status --strict` ends with 1 on such a table now**, where it ended with 0. Where the rows are to be kept apart, declare a
  `postgres::policy(…)`. Where the table is closed on purpose, say so with a policy by hand, which the warning takes for an answer:
  `CREATE POLICY closed ON app.note USING (false);`. `ALTER TABLE … DISABLE ROW LEVEL SECURITY` ends the warning too, and shows all of its
  rows to every role with a grant.

### Documentation — a database whose policy is for a role (#417)

- The guide of existing databases tells how to take over a table whose policy is `TO` a role, from `baseline` to `status --strict`, and why
  the policy of the schema is for every role. The message of `ORM554` leads there.

### Fixed — `ORM356` names the module that lacks the session value (#417)

- The message said "module 'the module of the schema'", and now names the module that has to declare the `session`. A replayed migration
  names it too. A `trait` or an `abstract entity` of another module reads the session of its own module (#421), so the module that
  extends it lacks nothing.

### Migrations — every command takes the options of a project (#417)

- `baseline`, `mark`, `script`, `lock` and `rebase` take `--project`, `--no-build`, `--configuration` and `--framework`, as `create`, `apply`
  and `status` do. They ask the project for its `GoodbDatabases` alone, and build nothing. Before, they refused the options, and from
  another folder nothing told them that the project is for one database.

### Migrations — `mark --converted --accept` takes a migration with other SQL (#408)

- Where this version writes other SQL for a converted file than the one that ran, as for a view whose sum is computed once (#369),
  `goodb migration mark --converted --accept <name>` records it. Before, the way was to forget it and all the later ones, and to mark
  them again, which left the history without the SQL of any. The history holds the SQL of this version then, the others are
  still compared, and the next `mark --converted` does not ask again.
- Without `--accept` it is refused as before (`ORM250`). The message has every statement that differs, of every such migration,
  tells them from those recorded without SQL, and gives one command that names all.
- It runs nothing: a view, an index or a check made with the old SQL stays. `status` tells whether a view or an
  index is what the schema says, and does not compare the condition of a check.

### Language, migrations — a chain of `??` is one `COALESCE` (078, #409)

- `a ?? b ?? c` is `COALESCE(a, b, c)` in queries, indexes, checks, policies, views and data statements, on both databases. It was
  `COALESCE(a, COALESCE(b, c))`, which gives the same value and is another expression for the database. `(a ?? b) ?? c` is the same
  chain. Now `adopt index` takes an index that somebody else made over `COALESCE(a, b, c)`, a query of Goodb uses it, and
  SQL written by hand uses the index of Goodb. A conversion is written for each value: `COALESCE(big, CAST(a AS bigint), CAST(0 AS bigint))`.
- A link stays a `COALESCE` of its own where its values would change: one of a `Float` inside a chain of a `Double`, and one whose
  `@postgres::column_type` is another than that of the values around it. So does each link of a chain that has such a type and reads
  columns of which one is in the primary key and another is not.
- **A database that an earlier version made needs nothing.** `status`, `apply`, `baseline`, `adopt` and `mark --converted` take the old form for
  the same expression, and nothing is made again. The files and the lock stay as they are.
- **An index that is already there keeps the old form until it is made again, and neither database uses it for the new queries.**
  If queries search or order by such a chain, make the index again when you deploy, in a migration of your own: `remove index(name: "…")`
  and `add index(…)` with the same name in two files, or by hand, which no command reports. On
  PostgreSQL:

  ```sql
  CREATE INDEX CONCURRENTLY sale_moment_new ON shop.sale (COALESCE(planned, started, created));
  DROP INDEX CONCURRENTLY shop.sale_moment_idx;
  ALTER INDEX shop.sale_moment_new RENAME TO sale_moment_idx;
  ```

### Migrations — what `status` says of a view that differs keeps its grants (#407)

- On PostgreSQL `status` and `baseline` said to drop a view with another query, and `DROP VIEW` takes its `GRANT`s with it: the role of the application
  was left without the view. Where PostgreSQL can replace the view, the message has the `CREATE OR REPLACE VIEW` to run now, which keeps the owner, the
  grants, the comments and what reads it. It names the options that the view would lose, as `security_barrier`.
- Where the columns are others, and for a materialized view, which has no `OR REPLACE`, it says that the grants go with the view and have to be given
  again. Of a view that lacks a column it says both ways where the types were not compared, as in `apply`.
- The advice of `ORM699` for a view that is materialized in the database alone says it of the grants too. SQLite has no grants, and its message is the same.

### Converter — a text of C# is changed only where it reads as GoodbQL (#407)

- `$"session:: no where, {n}"` became `$"session.no where, {n}"`. `session::` and `std::` count only right before a name now, and `session::x` in C# only with
  something that makes an expression of it: an operator, a call, or a clause. `"session::user"` and `$"session::{id}"` alone may be a label or the key of a cache.
- A sentence with `from … in …`, `query failed (…)`, `is required` or `when empty`, the text of a log with `{Name}` and a regular expression are no longer
  taken for GoodbQL. A value alone with `is null` may be C#.
- What is in doubt is listed with its line, and left. So a run may list more texts than before: write those that are GoodbQL by hand.

### Language — a computed value after `returning` is told as one (#407)

- `returning lower(k.email)` said that the alias `lower` is not declared (`ORM022`), and `returning k.paid + 1` was a syntax error alone. A call, an
  operator, a literal and a value in parentheses are one `ORM001` at the value, also inside `{ … }`, which says what `returning` takes and where to compute the value.

### Language — `across_tenants: true`, for a `unique` that is meant for all tenants (118, #419)

- `unique(subdomain, across_tenants: true)` turns `ORM361` off for that rule alone. Every form of `unique` in `rules` takes it, and so does
  `postgres::no_overlap`. The SQL, the name, `matched by` and the migrations are those of the rule without it.
- `ORM706`, an error, is the word where it silences nothing: in an entity without a policy, in a materialized view, in a rule that has the member that
  the policy compares, and in a migration. `across_tenants: false` is `ORM109`.
- The message of `ORM361` shows both ways: with the member of the policy, or with the word. A project that turned `ORM361` off can turn it on
  again, and write the word where it is meant. Where the `@unique` is of a `scalar`, whose members all keep it, the message says to take it off
  the scalar first, and to write the rule in each entity.
- The editors complete the word. The grammars read it as they were.

### Language, migrations — `includes_end: true` of a `postgres::no_overlap`, for a period whose last day belongs to it (115, #412)

- `postgres::no_overlap(first_day, last_day, per: person, includes_end: true)` refuses a leave from the 12th beside one until the 12th,
  with `daterange(…, '[]')`. It is for two members of `Date`, and needs `check(first_day <= last_day)`, or `<`; with a `DateTime` or a
  `LocalDateTime` it is `ORM036`. A rule without it is what it was.
- **Migrations**: an exclusion over `daterange(a, b, '[]')` that a `sql` block made is taken by `adopt postgres::no_overlap(…, includes_end:
  true)`. One over `daterange(a, b + 1)` is another one. A change from one rule to the other is a `remove` and an `add`.
- The editors complete the option. The grammars read it as they were.

### Fixed — a `let` before `from` that is computed from another one is one value, also under a policy (107, #406)

- `let begins = datetime(day, "00:00", tz)`, where `tz` is a `let` that reads rows or calls a function, was written again at each place
  that read it. Under a policy PostgreSQL then searched no index by it and computed it for each row of the tenant: over 20,000 rows, 0.7 s
  and not 0.3 ms. It is computed once now, in the `WITH` of the statement, and the index serves the filter. So is any value that is
  computed from such a `let`, as `total + 1`, and one in the parentheses of a query inside.
- The SQL of these queries changes, and their results do not. A `let` of parameters alone, and one of a view, have the SQL that they had.
- The guide of `datetime` says what a policy does to a filter that calls a function of another row, and how to write it.

### Language — a `Date` takes days (117, #411)

- `day + n` and `day - n` are a `Date`, with `n` an `Int` or a `Short`, and `last - first` is the `Int` of the days between. So one day is
  `where b.starts >= datetime(day, "00:00", tz) && b.starts < datetime(day + 1, "00:00", tz)`, with one parameter. It goes wherever
  arithmetic goes, `b.last_day += 7`, a `check` and an index over a computed member included. It was `ORM065`, or `ORM132` in a `check`.
- A day out of the calendar of C# is never a null. PostgreSQL goes on with the year 10000, so a filter compares as it should, and reading
  such a day in C# fails. SQLite fails the statement, for 9999-12-31 and 0001-01-01 as the result of another day too.
  `DateOnly.MaxValue` and `MinValue` stay what they are with any number of days, and the days between one of them and another day fail on
  both.
- A `DateTime`, a `LocalDateTime` and a `Time` still take no number. `ORM065` now says why, and what to write, as it does for `1 + day` and
  for a `Long`.
- A row of `group { … }` written alone in a list, as in `where x.paid in x`, is told to be a row (`ORM065`), as one of `group o` was. It was
  an unknown name (`ORM012`).

### Language — half of an optional reference is refused by the build (086, #116)

- A literal `null` beside a value in the own parts of one optional reference, as `b.seat.row = null; b.seat.col = 1`, is `ORM636` at the
  `null`. The `CHECK` of the table refused each row that was to hold it. Give every own part a value, or write `b.seat = null`. A
  mutation that has such a half in one of its branches alone, as in `else update`, does not build any more either.
- It is told in `insert`, `set`, `else update` and `update … matched by`, also of what `same` copies. Parts that are all `null`, a shared
  part, a value that may be missing and one with `??` are as before.

### Migrations — what leaves while an external key becomes wider keeps the type of its column (#389)

- `create` could record a kept reference as a `bigint` whose column is still an `integer`, and said nothing. A later `restore` did not
  change the column on PostgreSQL, and from `Int` to `Decimal` it was refused on SQLite. It was so in two cases, where something else
  refers to what leaves until later in the migration: an external entity that is **adopted** with a wider key, and a reference to an
  entity of the project **whose own key holds a reference** to the external one.
- It writes two migrations now, as for the other new keys of an external entity (#287): first what leaves, and then the key. Where the
  key cannot wait it refuses, and says to take what leaves out of the schema first. A project on SQLite alone, where an `Int` and a `Long` are
  one type, still gets one file in these two cases.
- A file that is there already stays as it is. If it kept such a reference, compare the type of the column with that of the key before you
  restore it.

### Fixed — the editors read each end of an item that the build takes (090, #114)

- The Tree-sitter grammars showed an error on three texts that build: a `;` after a clause of a query, as in `from i in Item; where …`;
  `postgres` and `::policy(…)` on two lines; and a field named `true` or `false`, as in `select w { a = w.id; true = w.set }`. Two `;`
  after a command of a mutation are read too. The TextMate grammars color such a field as a field.
- What the compiler takes, its SQL and its C# are the same. A `scalar` without a name above an `entity` no longer says that the entity
  does not exist where an `alias` names it.

### Language — a `unique` with and one without `distinct_nulls: false` over the same members is a warning (#373)

- `unique(hall, code)` beside `unique(hall, code, distinct_nulls: false)` is `ORM705`, at the one without the argument, and names the
  place of the other: with a missing value an `insert … matched by` updated the row on PostgreSQL and was refused on SQLite, and
  nothing said so. Keep one of the two: the one with the argument holds all that the other does. The order of the members changes
  nothing, one of the two may come from a `trait` or an `abstract entity`, and the one that is left out may have a `where:`, which then
  leaves the `matched by … where …` too. Where others inherit the one without the argument, write the argument there and leave out the
  other one.
- A project for PostgreSQL alone is not told. Migrations are not judged by it: a history with both is replayed, and `create` removes the
  one that leaves the schema.
- A project that takes warnings as errors stops at it, or keeps it a warning with `<WarningsNotAsErrors>ORM705</WarningsNotAsErrors>`.
  The SQL is the same.

### Language — an index over a member that an extension computes of a row (106, #304)

- `index(net)`, `postgres::index(net)` and `unique(net)` take a computed member of the entity, alone or beside others, with the options
  that they have. The index and every unit have the same text, literals included, so a unit that filters by the member searches the
  index, under a generic plan too.
- A body that reads `now()`, or that the database cannot hold in an index, is `ORM508` at the member. On SQLite so are a comparison of two
  `Decimal` and `ends_with`. `matched by` does not name a `unique` over one, as it does not name one over a call.
- **Migrations**: a file has the expression, as `add index((total - (discount ?? 0)) desc, id, name: "sale_net_id_idx")`, and `create` makes
  the index again when the body changes, directly or through another member. `status`, `adopt` and `baseline` compare it.
- An index whose key is no computed member has the SQL and the migrations that it had.
- The editor offers a computed member after `each` and in `select distinct { … }`, and the collections and groups that an aggregate reads by
  `each`, as `sum(o.lines.each`. The hover of `each` shows what it is of. A name is offered on the line after a `null` branch.

### Language — what the SQL reads more than once runs once: the query of an average, and a call of the database (#384)

- `average(from o in Order … select <a value>)` wrote the value in its sum and in its count, so a query in it, or a call of a function of
  the database, ran twice for each row. It runs once now, on both databases, with the same result. On SQLite the average of a
  `Decimal` ran it once already, and its SQL is the same.
- On PostgreSQL a function of the database that is not `VOLATILE` was called several times for each row where its result stands in a
  computed `Decimal`, a text that is read as another type, the `Json` that a key is read from, the `Map` whose keys are counted or the zone
  of `in zone` or of `datetime(day, time, zone)`. It is called once now, and so is a query in the zone of `datetime`. SQLite called it once
  already.
- As they were: a value that reads a member of a view, or of a query in `from`, which holds the query; and a call in an aggregate of a
  group, which `average` makes twice for each row, and on SQLite a `count` of distinct values that may be null as well.
- A view that holds such a value has another SQL now. One that an older version made stays in the database, with the right values and
  the old cost: `migration create` writes nothing for it, and `apply` says nothing. `status` and `baseline` warn of another
  query until the view is made again, as the warning says. `migration mark --converted` refuses (`ORM250`) a converted file that made it.
- `ORM001` of a value with a name in `returning` shows the key of the entity as its example, `{ o.number }` and not always `{ o.id }`.

### Fixed — a long chain of operators in a value ended the compiler (#392)

- A chain near the limit of 512 links in a value that a mutation assigns, a `let` or the argument of a function (`a + b + …`) could
  end the compiler or the editor with a stack overflow, where the generator runs with a stack of 1 MB. It builds now. The limit is the
  same, and so are the SQL and the C# of what already built.

### Language, migrations — `@pure`, a function that gives the same for the same arguments (111, #334)

- `@pure` before a `function` of the database says that in one statement two calls with the same arguments give the same result, and
  that a call changes nothing. Without it nothing changes.
- A named query that is read twice, a `let` before the `from` of a view and an argument that a body reads twice are then written where
  they are read, so an index serves a filter outside. A `let` after `from` that names no row is one call, not one for each row, and what was
  `ORM703` for want of a place builds.
- The messages of `ORM703` name the function that `@pure` would free. Anywhere but before a function of the database it is `ORM036`.
- **Migrations**: `create @pure function …` and `alter @pure function …`. `status`, with the project and a connection, and `apply --project` warn
  of a `@pure` function that PostgreSQL has as `VOLATILE`, with the `ALTER FUNCTION … STABLE` that ends it.
- Completion offers it, hover shows it, and the Tree-sitter grammars read it before `function`.
- The editor no longer offers an index, nor its `include:`, a member whose column it has already by a reference that shares it, which was
  `ORM508` or `ORM510`.
- The editor offers a query that a `let` names where a query in parentheses reads its rows, as in `(from r in rows …)`.

### Language — `null` as a branch of `? :` wherever a value is computed (113, #371)

- `state == "Open" ? deadline : null` is taken in the body of a function, a `let`, a `select`, a `where`, an `order by`, an argument and an
  operand, nested ones included. It was `ORM001` outside the value of a `set` and of an `insert`, which keep what they do.
- The other branch gives the type, and the result may be missing: it is `DateTime?` here. A parameter or a declared result without
  `?` and a required member refuse it. Two branches that are `null` are `ORM065`.

### Language — `datetime(day, time, zone)`, the instant of a date and a time of a place (109, #294)

- `p.until > datetime(day, "00:00", p.tenant.tz)` compares a stored instant with the start of a day of a place, by the index of
  `until`, and with nothing computed in C#. It takes a `Date`, a `Time` and a zone as that of `in zone`, and gives a `DateTime`.
- **Where the clocks skip that time or show it twice, it is the later of the two instants**, on both databases, also for a midnight.
- It is read where `in zone` is: in queries, views, mutations, the body of a function and the data statements of a migration. A
  `check`, a policy, an index, a key and a `@default` refuse it, and say to store the instant in a member.
- It is a function of the language, as `now()`: a `function datetime` of a module comes first there, and `std.datetime(…)` is always
  this one.
- The editor offers a `DateTime` and a `LocalDateTime` where a function takes a `Date` or a `Time`, which their members give.
- The Tree-sitter and TextMate grammars color `datetime(` as they color the other functions.

### Language — a project on PostgreSQL alone is not told of SQLite in the body of a function (#368)

- `ORM066`, that SQLite changes the case of ASCII letters alone, was told of `lower(…)` and `upper(…)` in the body of a `function`, also with
  `<GoodbDatabases>PostgreSql</GoodbDatabases>`. It is not now. A project that SQLite runs still gets it there, once.
- A `scalar` as a parameter or the result of a `function` is still `ORM370`, which now names the type to write: `DateTime` for a
  `scalar Instant extending DateTime`. It takes the members and the parameters of the scalar as they are.

### Language — a query in a value that the SQL reads more than once runs once for each row (#369)

- On PostgreSQL a query in parentheses ran several times for each row, up to seven, where it stands in
  a `Decimal` that is computed, as `sum(from b in Booking … select b.total)` or `r.limit - sum(…)`;
  a text that is read as another type, as `max(from …) as Int`; the choice of the `Json` that a key is read from, or of the
  `DateTime` collection that an item of a nested query gives; the `Map` whose keys are counted; or the zone of `in zone`. It runs once now, and the rows are
  the same. SQLite ran it once already.
- Two cases are as they were: a value that reads a member of a view, or of a query in `from`, which holds the query, and the argument
  of `average(from … select …)`, which is in the sum and in the count.
- A value with no such query has the SQL that it had, the `sum` of a group included.
- A view that holds such a value has another SQL now. One that an older version made stays in the database, with the right values and
  the old cost: `migration create` writes nothing for it, and `apply` says nothing. `status` and `baseline` warn of another
  query until the view is made again, as the warning says.
- `migration mark --converted` refuses (`ORM250`) a converted file that made such a view before, as the SQL that ran is not the one of the file, until
  `--accept` names it (#408).

### Language — what `returning` takes, and an index over a call under a policy (#370)

- `returning { o.id; n = o.total - 1 }` was `ORM024`, which said to write `o.n`, and there is no such member. It is `ORM001` now, which
  says that `returning` takes members of the row as they are.
- The guides say that PostgreSQL does not search an index over a call, as `index(tenant_id, lower(email))`, by that call for a role that a
  policy holds, and what to do: keep the normalized value in a member, and index that. Nothing changed in the SQL.

### Language — the `set` of an update takes an aggregate over a query (112, #340)

```goql
mutation close_case(id: Uuid) {
  update Case c
  where c.id == id
  set { c.closed_at = max(from e in Entry where e.case.id == c.id select e.recorded_at) }
}
```

- It was `ORM612`. Each of the seven is taken, alone or in a larger value, after `=`, `+=`, `-=` and `??=`, and in an update with `take`.
  On both databases the query sees the rows as they were before the statement, and the policies hold.
- `max`, `min` and `average` of no rows are null, which a required member refuses: write `?? value`.
- `update … matched by`, `else update`, `insert`, a collection by its name, a `when` inside the query, and the data statements of
  migrations stay `ORM612`. Completion offers the seven in `set`.
- An `update` with `take` whose value reads a member behind a reference that its `where` read too (`set { a.title = a.writer.name }`) is
  `ORM065`, as without `take`. It gave SQL that the database refuses.
- `x in (from …)` is still `ORM001`, and its message now writes the `any(from …)` that says the same.

### Migrations — a view that would lose something is refused in a few lines (#340)

- The error of a view that has to be made again, and would lose a trigger, a default or an option such as `security_barrier`, printed the SQL by
  which Goodb looks for them. It says what would be lost and what to do.
- The guide says how a check goes from SQL to the language [without running anything](../docs/guides/migrations.md#checks-written-in-sql).

### Language, migrations — `postgres::no_overlap`, periods that do not overlap (108, #293)

- `postgres::no_overlap(starts, ends, per: room, where: cancelled_at is null)` in `rules` refuses two rows of one room whose periods
  share a moment, with an `EXCLUDE USING gist` of PostgreSQL. The two members are `DateTime`, `LocalDateTime` or `Date`, the end is
  exclusive, and a missing end is no end.
- The entity has to have `check(starts < ends)`, a `per:` needs `postgres::extension btree_gist`, and a project that runs on SQLite,
  alone or too, is refused (`ORM036`).
- `else discard` without `matched by` covers it. The guide shows how two inserts that race end in no deadlock.
- **Migrations**: `add`, `adopt` and `remove postgres::no_overlap(…)`. `status` says `ORM645` of one that is missing or is another one.
- The Tree-sitter grammars read `per: (room, code)`. The editors complete the rule and say what it is.

### Break — `distinct_nulls: false` of a `unique`, in place of `nulls: same` (101, #348)

- `unique(shop, code, distinct_nulls: false)` is what `unique(shop, code, nulls: same)` was: two nulls are one value. The SQL of both
  databases, `ORM510` and what `adopt` takes do not change.
- `distinct_nulls: true` says what a `unique` is without it, and changes nothing. `migration create` writes only `false`.
- `nulls:` is `ORM105`, which says what to write. `tooling/convert-annotations` writes it in `.goql` and `.goml` files, in C# strings and in
  Markdown, wherever it stands inside of a `unique(…)`. A text of C# that has `nulls: same` with no `unique(` before it is yours to change.
- **Migrations that were applied are converted too**, in the order that the entry of 105 gives: convert, `goodb migration lock`, and then
  `goodb migration mark --converted` on each database, before `apply`. Nothing runs, and `create` finds no change.
- The converter no longer moves a `unique` over one member to the member when it has this argument, which stands in `rules` alone.
- Completion offers `distinct_nulls:` with `true` and `false`.

### Language — `matched by` takes a `unique` with `distinct_nulls: false` (101, #339)

- `matched by` named no `unique(…, distinct_nulls: false)` (`ORM090`). It does now, in every form, and there **a missing value meets the row whose
  member is missing**: `update Menu m matched by m.room_id == room_id, … else insert same` saves the one menu without a room.
- `==` in a `where` does not change, nor does `matched by` over any other key. A reference, a `Map` key and `GetAsync` go on not relying on it.
- A list with `else update` or `else keep` that leaves a member of such a key out is `ORM582`; write `= null`.

### Language — a `let` before `from` is one value for the whole query (107, #319)

- `let batch = new_id()` or `let total = sum(from s in Sale …)` before `from` is one value for the whole query, which every clause and
  every query inside reads. A function of the database is called at most once, and its value can be searched in an index. It was a
  syntax error, save for a query in parentheses. A `let` after `from` is one value for each row, as before.
- In parentheses, `(let n = new_id() from o in c.orders …)` and `count(let n = … from …)`, it is one value for each row around them.
  Where a call has no place to be computed so, it is `ORM703`.
- A `view` has it too. A value that calls a function is a new one in each statement, and with `@materialized` in each `refresh`.
- **Break**: a named query that calls a function of the database and is read more than once has its rows once.
  `let rows = (from s in Sale select { s.id; tag = new_id() })` gave other tags at each place. A filter outside of its
  parentheses now reads all its rows: write it inside. The SQL of any other query is the same.
  After the outer `from` it has them once for each row around.
- **Break**: such a query, read more than once, is `ORM703` where it selects a reference, and where a
  loop has no place for it, as after a `group`, or it selects a `Bytes` there. Select each value as a member, name it before the main `from`, or read it once.

### Language — functions that give nothing, called alone in a mutation (110, #295)

- `function lock_key(key: Long) = "lock_key"`, without a type before `=`, declares a function of the database that gives nothing. It was a
  syntax error. Its call, `lock_key(id)` or `module.lock_key(id)`, is a statement of a mutation, also in `atomic`.
- A mutation that has only such calls gives a `ValueTask`. Beside other commands they leave the result as it is.
- `pg_advisory_xact_lock` and `pg_advisory_xact_lock_shared` need an `atomic` or a transaction of the session. Without one the mutation throws
  `InvalidOperationException` before it sends anything.
- A function that gives a value, or has a body, called alone is `ORM374`, and so is one that gives nothing where a value is.
- `ISession` has a new member, `RequireTransactionForLock`, which generated code calls. A class of yours that implements the interface needs it.
- On SQLite the log says 0 rows, and no longer -1, for a statement that the driver counts no rows of, as on PostgreSQL.
- The grammars and the completions read both.

### Language — `extension`, computed members of value types and scalars (106, #304)

- `extension Date { quarter: Int { (this.month + 2) / 3 } }` at the level of a module gives the values of a type members that the
  build writes where they are read, as `o.day.quarter`. Each is a function with a body (103) of `this`. A `scalar` is
  extended as well, and what extends `String` is of the scalars over it too. An `extension` serves the whole project.
- A member of a missing value is missing. A literal of a body is written in the SQL, and is no parameter.
- A name that the type has already is `ORM371`, at both places where two extensions give it.
- The editors complete the members after a `.`, show the body on hover, and find the places that read one.
- `extension` and `this` are words in their places only: names of today stay as they are.

### Language — `extension` of an entity, a trait and a view (106, #304)

- `extension Sale { net: Decimal { this.total - (this.discount ?? 0) } }` gives each row of an entity a member that is no column. So for a
  `trait` and an `abstract entity`, for every entity that has it, and for a `view`. It was `ORM140`.
- It is read as a column is, also through a reference: `s.net`, `s.customer.full_name`, `s.seller.full_name`. A list and a shape name it:
  `select s { id; net }`. `select s` does not bring it, the C# type does not have it, and no migration has it.
- What is written or kept takes none (`ORM374`): `insert`, `set`, `returning`, a `check`, a `policy`, the `where:` of a `unique` and the query
  of a `view`. Its body reads what the row itself holds: no
  member of another row, no collection and no query (`ORM700`).
- A name that the entity, or what it extends, has already is `ORM371`, at both places.

### Migrations — a member becomes a relation over the same column, and back (086, #146)

- `rename room_code to room` and `alter room: Room by (tenant_id shared, code)` in one block are one change: the column and its data stay,
  and the foreign key is added. The `alter` alone does it for a member that keeps its name. It was `ORM236`. `rename room to room_code` and
  `alter room_code: String` are the way back.
- What names the member goes on naming its column, as `room.code`: indexes, `unique`, checks, a primary key of several members, and the
  `by (…)` of who refers to the entity by it.
- `migration create` writes it where the name or the column is the same, and the part has the same type and size. It wrote a
  `declare`, or left the column for you to decide.
- A member that is the whole primary key, that another relation shares, or that a policy or an index with a call reads, stays a value
  (`ORM236`).
- Inside a `declare` nothing follows the member and nothing of this is refused: a file that was applied gives the schema that it gave. So
  does one that takes a rule away by the name that it had, as `remove unique(owner.id, day)` after `alter owner: Int`.
- **Break**: where one file makes it a value and a relation again (`alter owner: Int; alter owner: Room`), the rule names `owner` from then
  on, and `remove unique(owner.id, day)` in a later file is `ORM236`. Write `remove unique(owner, day)`.
  **If a database already ran such a file**, change it so, run `goodb migration lock`, and then `goodb migration mark --converted` on each
  database: nothing runs.
- **Break**: a value that becomes a relation which shares every part of its key, to an entity that comes later in the file, is `ORM236`. The
  migration dropped the column of the value, with its data, once it was given `--allow-destructive` (`ORM245` without it). Write `drop`
  for the member, or a `declare`.
  **If a database already ran such a file**, that column is gone. Write in the file what it did, `drop room` and
  `add room: Hall by (tenant_id shared, code shared with c)` in place of the `alter`, run `goodb migration lock`, and then
  `goodb migration mark --converted` on each database: the SQL is the same, and nothing runs.
- A value that becomes a relation to an entity that comes later in the file is held to its type and to the type of its column there
  (`ORM236`, `ORM255`), as where the entity is there already, once the parts that `by (…)` names are there. It replayed, and `apply`
  refused it. A smaller size over the same column, as under `@postgres::column_type("text")`, is taken as it was. Where a
  `declare` creates the entity, `apply` still is what refuses it.
- The `restore` of a reference whose parts have other names since says `declare`, and no longer to drop the member, which loses the data.

### Language, migrations — `count(…) as Long` is a `bigint` all the way, and a view with other aliases is the declared one (#337)

- `count(…) as Long` was made an `integer` first on PostgreSQL, and failed over 2,147,483,647 rows. It is `count(*)` now. So `sum` of an
  `Int`, a `Short` or a `Byte` `as Long`, `sum` of a `Long` `as Decimal`, and `sum` and `average` of a `Float` `as Double` are
  computed in the asked type, on both databases. Without `as`, the SQL is the one that it was, but for an average on the right of
  `/` or `*`, which the third point is about.
- On PostgreSQL, `adopt view`, `status` and `baseline` take a view that differs from the declared one in its aliases alone for that view.
  They said `ORM691`, or warned. All else is still a difference.
- An average that the SQL writes as a sum over a count divided twice on the right of a division: `6.0 / average(…)` gave a wrong value,
  without an error, on both databases. It has parentheses now, also on the right of `*`. A query or a view that has one of
  these forms has another SQL. One that divides by an average gives another value, the right one. A product may change in its last
  digit: `3.0 * average(…)` of a 1 and nine 0 was `0.3` and is `0.30000000000000004`, as `average(…) * 3.0` was already.
- A view that has such an aggregate or such an average has another SQL now: a database that has the old one gets the warning of another
  query from `status` and `baseline`, and on SQLite from `apply` too, until the view is made again.
  **A view that divides by an average gives the wrong value until then**, and nothing makes it again by itself: its text is the same, so
  `migration create` finds no change, and on PostgreSQL `apply` does not compare it. Drop it, and run the `CREATE VIEW` that
  `goodb migration script` writes for it. Give back the grants that it had.

### Language — a computed member of a group is one value under an operator (#355)

- **It gave a wrong value and no error.** With `group { gap = s.low - s.high } by … into g`, `-x.gap` was `(-low) - high`, on both
  databases. It is `-(low - high)` now. Build again what reads a computed member of a group so.
- `!x.either`, `x.either == x.open`, `x.either in values` and `x.either is null` took only a part of a member that is a condition, as
  `either = s.low > s.high || s.open`. PostgreSQL refused some of them as a syntax error.
- On SQLite, a member that is computed in a `Float` or in a narrower whole number lost its place beside a wider one: `x.total / x.ratio`
  was `total / weight / scale`, and `x.large - x.gap` was `large - low - high`.
- The `not` that the SQL of `all(…)` begins with was read over the whole of `all(…) in values`, on both databases. It is one value now.
- A computed member may have parentheses in the SQL also where its value was right, and so may `all(…) == x` and `all(…) != x`. A view
  that has one of these has another SQL now: a database that has the old one gets the warning of another query from `status` and `baseline`, and on SQLite from `apply` too,
  until the view is made again.

### Migrations — what is external is asked for once the files before it ran (#331)

- A project may make a view with its own SQL and read it as `external view`, in one run on a new database: `apply` asks for an `external view` or an
  `external entity` right before the migration that declares it, where a pending migration before that has a `sql` block for the
  database. It said `ORM436` before the first migration, although that SQL was about to make it.
- What is missing or differs then stops the run there. The migrations before it stay applied and recorded, and the message names the file.
- One that is declared more than once is asked for at each declaration: whole at the last, and at an earlier one for what the last would refuse
  too, as the files between them are over that table.
- What no pending file could make is still asked for before anything runs. `status` says what it said, and `baseline` no longer asks for what
  a pending file may make.
- **A script asks too**, at the same places. It asked nothing, so one over an external table that is missing or differs now fails with
  `ORM436`, where it went on. In a file `without transaction` it does so only in a tool that stops at the first error, as the script says.
- What is external in a module that a pending file renames is asked for under the name that it has before that file.

### Language, migrations — `@materialized` and `refresh`, a view that keeps its rows (099, #276)

- `@materialized` before a `view` has PostgreSQL keep its rows. After its query, `rules` takes `primary`, `unique` and `index`, which
  are its indexes, over its members and no call of a function. On SQLite it is a plain view, with the present rows and no index.
- `refresh View` and `refresh View concurrently` are statements of a mutation, which run its query again. They count no rows: alone
  they give a plain `ValueTask`, and beside other commands they leave the result as it is. SQLite is sent nothing.
- **It never shows what a policy hides**: one that reads an entity with a policy is an error, through other views too (`ORM688`). Row level
  security that the schema does not say is asked of the database by `EnsureCreated`, `apply` and scripts before the view is made, again at the end of every migration, by an `EnsureCreated` that finds the view there, and by `status` (`ORM699`, new).
  A file `without transaction` is asked before its first statement too, and refused with nothing done. `EnsureCreated` gives the statements that
  drop the view that is there, and `status` asks of a view that differs from its file too (#324).
- `ORM697` (new) is a `refresh` of what is not materialized, `concurrently` without a key, or one that a `with` holds.
- **Migrations**: `create @materialized view … { … rules { … } }`, and `alter` and `adopt` of one. A change of the `rules` alone keeps the
  rows, and data that the same file writes after the view is in them. A view that has an index which no migration made is not made again without a word: the migration stops.
- The Tree-sitter and TextMate grammars read `rules` in a view, and `refresh`. The Zed extension pins them, as version 0.43.0.

### Migrations — an entity that becomes a `view` of the same name (#308)

`migration create` refused its own text: `There is an entity 'Revenue' in module 'sales' already.`

- An `external entity` becomes the view with `adopt view`, which now takes one too: `apply` compares the view of the database with
  the query. One with another `@table` is forgotten with `drop entity`, and the view is made.
- An `entity` with a table, live or kept, gives a `todo` that says to move the rows and to write its `drop entity`. No table is
  dropped by itself, and one that a renamed entity takes over is not told to go. What becomes an `external view` over a kept table gives the same.
  Only the views that read such a name wait with it, and those that call a function whose parameters wait for one of them.
  What reads an `external view` is written where the table answers it, and waits where it does not.
- On SQLite a migration no longer drops and makes again the views when it changes no table. Two views of which one reads the other
  could not be adopted in one file for that.
- A kept module that comes back with views alone and another `@schema` is moved there.

### Language — a name that is written twice in a nested query is `ORM028` (#323)

`select { c.id; list = (from o in c.orders select { o.id; id = o.total }) }` built, and the C# that it gave did not compile
(`CS0102`). Two members of one name in C# are now refused there at the second one, as in the `select` of a unit, also in a
query that a `let` names. So is a name that no record can have, as `equals` (`ORM115`), where no `into` names a type of
yours. A query that is a source says `ORM687`, as before.

### Break — what the language brings is called as what a user declares (105, #303)

The methods of a text and of a collection, `std::now()` and `session::x` are gone. Each is `ORM105` at its place, which gives the
whole text to write. The converter writes them all: see the table of the entry after this one.

- **The functions of the language** are `upper`, `lower`, `trim`, `starts_with`, `ends_with`, `contains`, `length`, `has_key`
  and `now`. They are called by their name, `lower(trim(b.title))`, and the SQL is the one of before.
- A function of your module that has one of these names comes first, and `std.lower(x)` is then the one of the language.
- `upper`, `lower`, `trim` and `length` are keys of an `index` and of a `unique` with no `function` that declares them:
  `unique(lower(email))`.
- A `function lower` that your schema does not need any more may go. Where a view calls it, write `std.lower(x)` in the view
  first: the migrations still have the function, and `create` refuses `lower(x)` there with `ORM688`, which says so. In an index,
  a `unique` and a `@default` there is nothing to change: `create` writes `std.lower(x)` in the migration by itself.
- `@default(now())` and `@default(session.tenant_id)`.
- `std`, `session` and `pg` name no module, entity, row, binding, parameter or function (`ORM064`). A member may be called
  `session`.
- `(a ?? b) in row.tags` no longer writes in the SQL the parentheses that `in` asks for. A view or a data statement of an applied
  migration that had this form already gives another SQL, and `mark --converted` refuses it: take it by its name with `--accept` (#408).
- Functions are nested up to 128 deep.
- Editors: completion and hover know the functions, and the grammars color them. The Zed extension is version 0.45.0, and the
  plugin of Orca 0.2.2.

**What to do, in this order**, for a project that has migrations:

1. Convert the project, `.goml` files too: `dotnet run --file tooling/convert-annotations/convert-annotations.cs -- .`. Look at the
   diff, and write by hand what it lists.
2. `goodb migration lock`, and commit the files with their lock.
3. On **each** database that applied a converted file, `goodb migration mark --converted --connection "…"`. It runs nothing of a
   migration: it compares the SQL that ran with that of the file, and records the new hash. `status` then says that all is up to date.
4. Only then `goodb migration apply`.

- **Who forgets step 3** loses nothing: `apply` stops at the first converted file with `ORM240`, which gives the command, and runs
  no migration, not even a new one. Mark the database, and apply again.
- **A deployment that runs `apply` alone** has to run step 3 before it once on each database that has a history. Take the step
  out again after that: on a new database, with no history, `mark --converted` is an error, and `apply` alone is right there.
- Do not write a new migration for the conversion: `create` finds no change.

### Converter — what the language brings is written as what a user declares (105, #303)

`tooling/convert-annotations` rewrites the forms that go, in `.goql` and `.goml` files, in C# strings and in Markdown:

| Before | After |
| --- | --- |
| `b.title.Trim().ToLower()` | `lower(trim(b.title))` |
| `b.title.StartsWith(x)`, `b.title.Contains(x)` | `starts_with(b.title, x)`, `contains(b.title, x)` |
| `b.tags.Contains(x)`, `!b.tags.Contains(x)` | `x in b.tags`, `x not in b.tags` |
| `b.names.ContainsKey(k)`, `b.title.Length` | `has_key(b.names, k)`, `length(b.title)` |
| `std::now()`, `session::tenant_id` | `now()`, `session.tenant_id` |

- It writes `std.lower(x)` where the module declares a function `lower`, and `lower(x)` everywhere else.
- It reads the schema of the project, or the migrations before a `.goml`, to tell a text from a collection. Where that does
  not tell, it leaves the call and prints the line.
- `{ b.title.Length }` is `{ length = length(b.title) }`, as is a key of a group, so that the member keeps its name in C#. What
  reads it, `g.Length`, is `g.length`.
- It leaves, and lists: such a member beside another one called `length`; a
  `session::x` where a row, a binding, a parameter, a module or a member of the entity is called `session`; and a text of
  C# or a code span that may be no GoodbQL, such as `value.Trim()`.
- **What to look at by hand**: each call that it leaves is printed as `file:line: left as it was: …`, and you write that one. In
  C# strings and in Markdown it does not see the functions that your `.goql` files declare, and prints nothing of it: where
  the project has a `function lower` of its own, `x.ToLower()` there becomes `lower(x)`, which is a call of yours. Write
  `std.lower(x)`. In `.goql` and `.goml` files it is right.
- In Markdown it now also reads the code spans of a sentence and the `<!-- example:… -->` comments, for these forms alone.

### Language — what an error of a name says to write (#347)

- `ORM028`, two members of one name in a `select`, says "list it once, or write another name before '='". `ORM115`, a name that no record
  can have, says only what helps there: another name before `=`, or another name for the query or the mutation where its record has that name.
- `ORM115` is said once for the shape of an item of a `Map`, also where a `let` names its query and two members read it.
- A name of a function for a database that does not exist, as `mysql::"coalesce", sqlite::"coalesce"`, is `ORM380` alone. It was
  `ORM370` too, for a second name of no database, or for one over the 63 bytes of PostgreSQL.

### Migrations — a view may call a function (#311)

- `migration create` writes the `create function` that a `view` calls, plain or `@materialized`, before the view. It wrote the view alone,
  and its own file was refused: `Unit 'V' calls 'f', which is not declared`.
- `alter function` makes the views that call it again, and `drop function` is refused while one does.
- `select distinct (…)` in the view of a migration is the call where the module declares a `function distinct`, as in the build.
  While the migrations have it and the schema does not, `create` refuses such a view, and `status` says it in place of the drift
  (`ORM688`): write `let value = (…) select distinct value`, or `select distinct x` where the parentheses hold the whole value and it
  begins with a name (#346).
- A file that was applied before is still read. Where the function cannot be called so, as it takes another type, the view has the
  distinct values that it had. A file by hand with the view above what it names is refused there, since it is the call; and one where a later
  `alter function distinct` makes the call fit has distinct values, where alpha.6 read the call: `create` writes none of the two.
- **What to change**: where the function can be called so, the replay reads the call, and a database that applied the file before has
  distinct values. For the call, write `drop view` and `create view` with the same query in a file by hand (`create --empty`), and give the
  privileges of the view again: an `alter view` of the same query runs nothing. For the distinct values, name the value with a `let` in
  the schema, as above, and `create` writes the `alter view`.
- A `delete`, `update` or `insert` over a view that cannot be read at its line, as after an `alter function` of what it calls, is
  `ORM239`. It was an exception (#346).

### Language — a name that no record can have is `ORM115` in every `select`, and `into` takes it in all (#327)

- `from e in (from o in Order select { equals = o.id }) select { e.equals }` built, and the C# that it gave did not compile
  (`CS8866`). So did `select e` and `select e { equals }` there, in a unit and in a nested query, and a value that a shape
  names, as `select o { id; equals = o.total }`. They are `ORM115` now.
- With `into`, the type is yours and may have such a member: `select { clone = o.id } into My.Copied` was `ORM115` in the
  `select` of a unit. So was, there and in a shape, a member with the name of the record that `into` leaves out. Only a
  repeated name (`ORM028`) and one that leaves no C# name, as `_`, are refused.

### Migrations — a reference that leaves while a key changes (#287)

- `migration create` refused its own text (`ORM236`) where a reference left the primary key of its own entity. The key is now
  removed before the `keep`, and both before the key of the target changes.
- The new key of an `external entity` waits in a `todo` where something that leaves cannot go before it: a reference in the
  primary key of its entity, a kept entity that comes back without the reference, and an entity that leaves while an
  external entity or a reference with a new target refers to it. The last was written, and a later `drop` of what was
  kept failed on PostgreSQL with `column "…" of relation "…" does not exist`. Run `create` once more for the key,
  with which new references to that entity come. Where nothing can wait, as for a reference that now goes to a new entity over
  that key, `create` refuses (`ORM236`) in place of writing such a file.
- A kept entity that comes back without a reference, over a key that changed while it was kept, gives a `todo` with the `drop`
  that has to go first. No column is dropped by itself.

### Migrations — a deferrable `unique` or primary key is not the declared one (#298)

On PostgreSQL, `status` says `ORM645`, and `apply` and `baseline` warn, of a primary key or `unique` that the database
has as `DEFERRABLE`, also `INITIALLY IMMEDIATE`, with the `ALTER TABLE` that makes it again as declared. They took it for the
declared one, though `else discard` and the other forms of `on conflict` fail with it at run time.

### Language — a function declared by a name that is syntax of PostgreSQL is `ORM370`, a break (#338)

`function first_of(a: DateTime?, b: DateTime): DateTime = "coalesce"` built, and PostgreSQL said that no such function
exists. The build now refuses `coalesce`, `greatest`, `least`, `nullif`, `trim`, `cast`, `current_timestamp` and the other
names that PostgreSQL has as syntax alone, without a schema or in `pg_catalog`, and says what to write (`a ?? b`).

- **What to change**: a function of your own that has one of these names, in any case, and was declared without its schema
  worked through the `search_path`. Write the schema: `"public.trim"`, and in a project of both databases
  `postgres::"public.trim", sqlite::"trim"`.
- `sqlite::"coalesce"`, a name with a schema of yours, and a project of SQLite alone stay as they were.
- The error names `sqlite::"greatest"` too, for a name that SQLite does not have and the application registers (#347).
- A migration that already declares such a name is still read.

### Editors — completion in the `select` of a query that is a source offers what it takes (#309)

- In a query that a `let` names, a to-one reference is no longer offered once the name is written as a source,
  `from x in p` or `also p`. Until then it is, since the query may still be a member, and also where only another name for it
  (`let q = p`) is the source.
- In the `select distinct { … }` of a query that is a source, is counted, or is a page that `any` tests, the collections kept in
  a column are no longer offered.

### Editors — a source and an `else` offer what the build takes (#350)

- In `from c in p.…`, a to-one reference is offered only where some path from it ends in a collection. `author`, of an entity
  that has none, was offered and refused (`ORM143`).
- In the block of `else update`, and in that of `update … matched by`, a member that gives a column of the key is no longer offered
  (`ORM091`): with `matched by s.venue`, where `venue` is `by (buffet shared, id)`, that is `buffet`. No part of
  such a reference is either, as `s.venue.id`.
- After `same except`, neither the members of `matched by` nor those that give a column of it are offered (`ORM591`).

### Editors — completion offers the rows alone after `group` (#301)

- A `let`, and a row of an outer query, were offered there, and the build refused them (`ORM616`).

### Editors — completion offers less of what the build refuses (#314)

- A group is offered as its keys, `g.code`, where a value stands, and no longer as `g`, which is none (`ORM617`).
- `order by` and `pick … per` are offered no parameter, no `std::now()` and nothing else that every row has alike, until an
  operator follows.
- `select` of a query is offered its row, and not what a `let` or a `join` names (`ORM022`).
- A list is not offered a name that it has, unless a path goes on from it, as `day.year`: in `by`, in `select { … }`, in a
  key, in an index and in its `include:`.
- What `Contains`, `StartsWith`, `EndsWith`, `in` and the key of a map look for is offered by its type.
- A `Set` in a shape is written with its own key, `labels: { code }`, and not with the primary key of its element
  (`ORM303`).
- No `into` is offered in a `view`, and no named query in a `join`.
- No entity is offered as a source before `also`, as the type of a member with `@primary`, or where its name means another
  type of the module.

### Language — a `policy` over a `JsonText` is no longer told to compare it (#278)

- `ORM358` of a path into a `JsonText` in a `policy` ended with "compare '…' itself", which is refused too.
- `ORM030` of a comparison of a `JsonText` in a `policy` names the `policy`, and not a `check`.

### `select distinct` before a parenthesis (#291)

`count(from s in Staff select distinct (s.code ?? ""))` counts the distinct values of the expression. In a query in
parentheses, `distinct (` was read as the call of a function `distinct` (`ORM372`). Where a schema declares `function distinct`, `distinct(…)` is still the call of it, and no program
that built changes.

### Editors — completion offers a reference where a member is selected

- In `select { a.title; a.| }`, of a query or of a `view`, the to-one references of the row are offered with its values.
  They were left out, though `a.writer` may be selected.
- A list offers only what its `select` takes: a `view` no collection of values, and a query that is counted, tested or a
  source only values.

### Break — a parameter says what it is when it is left out, and `optional` is gone (100, #252)

`?` says that the value of a parameter may be missing, and `=` what it is when the caller leaves it out.

```goql
# before
query search(status: String, name: optional String, ids: optional List<Int>) { … }

# after
query search(status: String, name: String? = null, ids: List<Int>? = null, size: Int = 20) { … }
```

- `optional Type` is `ORM001`, which shows the line to write. The converter (`tooling/convert-annotations`) rewrites it in
  `.goql` files, in C# strings and in Markdown. The C# and the SQL of what it rewrites do not change.
- A default is `null`, which needs the `?`, or a number, a text, `true` or `false` of the type of the parameter. Other types
  take only `null`.
- `when` takes any `Type?` parameter of a query, also one that the caller always gives: `name: String?` with
  `where p.name == name when name`. It was `ORM069`.
- A `Type? = null` parameter may be selected, sorted by, and given to `??` and `is null`, as a `Type?` one. As `optional` it
  was `ORM065` or `ORM061` there.
- No parameter of a mutation has a default (`ORM062`), and those of a query that have none come first (`ORM063`).
- The grammars read the default and no longer take `optional` as a word of the language. The Zed extension pins them, as
  version 0.39.0. Hover shows the default, and completion offers `= null` after the `?`, and `null`, `true` and `false`
  after the `=`.

### Language — a check and the condition of an index read a part of a reference (#290)

```goql
rules {
  check((kind == "Class") == (room.id is not null), name: "class_has_room")
  index(room.id, tenant_id, where: room.id is not null, name: "seat_room")
}
```

- `reference.part` in a `check` and in the `where:` of an `index` and of a `unique` is the column that the entity holds for
  that part of the key, with the type of the part. It was `ORM132` and `ORM509`, which any other member of the target still
  is.
- A part that an optional reference shares with the entity has no value while the reference is null, as in a query.
- `room is not null` over a reference of several columns stays `ORM342`, and the message names a part to write.
- Migrations: the rule follows a rename of the reference and of the part. Where the part leaves the key while the entity is
  kept, `create` writes the `remove` of the rule.
- Completion offers those parts there, and finding references and renaming see them.

### Break — a `policy` in a project of SQLite alone is an error of the build (#215)

- With `<GoodbDatabases>Sqlite</GoodbDatabases>`, a `policy` that every database has to hold is `ORM696`, at the policy. It
  built, and `EnsureCreatedAsync`, `goodb migration apply` and the units of the entity refused it later, since SQLite has
  no policies.
- **Who has to change something**: a project that referenced only the provider of SQLite, says `Sqlite` alone now, and has
  such a `policy`. It no longer builds.
- Take it out and compare the session value in the `where` of each unit, or write `postgres::policy`, with which every
  session on SQLite reads and writes every row. Projects of both databases, and `postgres::policy`, are as before.
- SQLite refuses a migration that brings the policy even when a later one removes it. If no database has applied it,
  correct it there too and run `goodb migration lock`.

### SQL — the day of an instant has a range in the order and in the joins of a collection (093, #307)

- `(from k in b.counters order by count(from p in Payment where (p.paid_at in zone k.zone).date == day) select k.id)`, over
  a `List`, also bounds `paid_at`, and so does such a query in the `on` of a `join` of a collection. The zone is a column of
  a row of the collection, and the index of the instant was not used there. The rows of the result are the same.
- As in the other places, a wrong zone in a column fails the statement there only if an instant is near the day.

### SQL — a filter by the day of an instant uses the index of the instant (093, #281)

- `where (s.sold_at in zone tz).date == day`, and the same with `<`, `<=`, `>` and `>=`, also bounds `sold_at` in UTC, on both
  databases, in queries, `update` and `delete`. It read every row that the other conditions leave. The rows of the result are the same.
- A zone that the database does not know, in a parameter, a literal or a value of the session, now fails such a statement also
  where the table is empty (not under the `EXISTS` of a `delete` by a member of a reference). A wrong zone in a column fails it only if the instant of its row is near the day.
- A zone from a function of the database or a query, or computed from a column, has no range: such a filter reads as before.
- The text of these statements is longer, for who compares it. Nothing has to be written another way.

### Migrations — `ORM598` says more exactly what to do (#237)

- A foreign key that is made again over other columns, where the one of the database has `ON DELETE SET NULL` and the
  schema declares no `@when_deleted`: the message names the columns that are no longer set to null. It said that the whole
  clause would be lost and to add it, with columns that the new key may not have.
- On PostgreSQL, a key that is `NOT VALID` and is checked at another time than the schema says is told both at once:
  `ALTER CONSTRAINT` in `ORM598`, and `VALIDATE CONSTRAINT` in the warning. The second came only after the first was done.
- On SQLite, the time is to be written in place of the whole `[NOT] DEFERRABLE [INITIALLY …]` of the clause, so that no
  `NOT` stays before it.

### Language — a rule of the schema says what it does not read (#246)

- A `check`, the `where:` of an index and a `policy` said "relationship navigation is not allowed" of every dotted name,
  such as `at.year`. Now that is said of a relationship alone. A part of a date or of a moment, `Length` and what is inside a
  `Json` are said to be what the rule does not read, with what to write; and a name that is no member is `ORM031`.
### Functions — written in GoodbQL, with a body (103, #31)

```goql
function net(total: Decimal, discount: Decimal?) {
  total - (discount ?? 0)
}
```

- A `function` with a body in braces is written in GoodbQL: any number of `let`, and one expression, the result. The build
  writes the body where a unit calls it, on both databases. The database has no such function and no migration mentions it.
  `function f(…): T = "name"` is a function of the database, as before.
- The type of the result may be left out; hover shows the one that the build finds.
- An argument is one value, however often the body reads it: one that may change is computed once for the row, or is `ORM703`
  where it cannot be.
- New errors: `ORM700` (the body reads a query, an aggregate or the session), `ORM701` (it calls itself), `ORM702` (it is of
  another type than it says), `ORM703`, and `ORM704` (a call becomes too large). A `check`, a `policy`, a `view`,
  an index and a `@default` call none.
- The grammars read the body, and the language server completes, shows and finds the parameters and the `let`s in it. The
  Zed extension pins them, as version 0.44.0.
- **Correction, also of queries that call no such function**: on PostgreSQL, a `let` that calls a function of the database,
  names nothing of the row and is read more than once, as `let id = new_id()`, was computed once for all the rows. It is
  computed once for each row, as on SQLite and as the same `let` gives when it is read once. That holds after a `join`, a
  page and a `group` with a page. The SQL of these queries changes; a `let` that calls no function of the database keeps its
  own.
- **Correction, on both databases**: such a `let` of an inner query that is read twice or more and names no row, as
  `(from o in Order let m = new_id() select { o.id; m; again = m })` for each customer, had the same values for every
  customer. It is another one for each row of both loops now, also in an aggregate, `any` and `all`. A `let` of an inner
  query that reads a group around it by `count(g)` or `any(g)` alone counts as one that names no row. One that names
  another `let` that is computed once counts as one that names a row. After a `group` of the
  inner query that no `skip`, `take` or `pick` follows, nothing can tie it, and its SQL is as it was. So is the SQL of a
  `let` that names a row, of its query or of one around it: a function that gives a new value each time may give the same
  one for several outer rows.
- A `let` that is read once is written where it is read, as before, and an index over its function serves the condition.
  One that is read twice or more is computed once for each row, before any `? :`, `??`, `&&` or `||` that reads it is
  judged: a call that can fail belongs inside the branch and not in the `let`. A read in an aggregate, in a query in
  parentheses, or in the `order by` before a `skip`, `take` or `pick` counts as two.
- **What this costs**: a `let` that is read twice or more, calls a function of the database and names no row is computed
  once for each row. So with `let t = lower(text)`, `where o.name == t || o.note == t` can no longer search the index of
  `name`, and in a query in parentheses, a query that was computed once runs again for each outer row. Write `lower(text)`
  in the condition itself, or pass the value ready as a parameter.

### Indexes — the call of a function (101, #203)

- `unique(lower(email))` and `index(lower(name) desc, day)` in `rules`, with `where:` and `name:` as beside a member: a
  member of `index`, `postgres::index` and `unique` may be the call of a declared `function` over members of the entity and
  literals. Both databases create the index over the call. It was `ORM374`.
- Such a `unique` is an index and not a constraint, as one with `where:`: no reference, `Map` or `GetAsync` relies on it, and
  `matched by` does not name it.
- An argument that is no member and no literal is `ORM692`, which is new; a call that does not fit its function is `ORM508`.
- Migrations add, adopt, follow and remove it, `create` writes the function before it, and a function that an index calls is
  not dropped. Completion offers the functions, and the members inside a call.
- `status`, `baseline` and `adopt` compare the call with that of the database, and **now compare collations**: an index that
  orders a column by another collation than that of the column was taken for the declared one, and is told (`ORM574`) or
  refused (`ORM575`). Make it again without the collation, or take it out of the schema and keep it in `postgres::sql`.
- What is said of an index that differs shows its expressions, which were `(expression)`.

### Language — a filter that is left out, beside another and in parentheses (102, #253, #254)

```goql
query search(tenant: Uuid, name: String? = null, code: String? = null, since: Date? = null) {
  from p in Product
  where p.tenant_id == tenant
  where p.name == name when name
  or where p.code == code when code
  where any(from s in p.sales where s.day >= since when since)
  order by p.id
  select p
}
```

- `or where` follows a `where` and is another way to pass the same filter. With both given the SQL is
  `AND (name = $2 OR code = $3)`, with one it is that one, and with none there is no condition. A new `where` begins another
  group, joined by AND.
- A group in which no clause has a `when` is `ORM698`, which shows the filter with `||`. `or where` that follows no `where`, or in an
  `update` or a `delete`, is `ORM001`. `or` stays free as a name.
- `when` works in every query in parentheses of a query, also over a group (`count(from x in g where … when …)`). It was `ORM140`,
  and `ORM618` over a group. A mutation still has none.
- **Changed:** a parameter that may be missing, in the filter of a query in parentheses, is asked for at that filter. `ORM061` used to
  show the outer clause, and now shows the inner one. Where the `when` of the outer clause names it, nothing changes.
- The Tree-sitter and TextMate grammars read `or where`, and completion offers it after a `where`. The Zed extension pins them, as
  version 0.41.0.

### Indexes — nulls that are the same (101, #203)

- `unique(shop, code, nulls: same)` in `rules` refuses a second row whose `code` is null, and null stays apart from an empty
  text. PostgreSQL makes the index `NULLS NOT DISTINCT`, which needs version 15; SQLite makes it over
  `(shop, ifnull(code, ''), code IS NULL)`.
- It is an index and not a constraint, as one with `where:`: no reference, `Map` or `GetAsync` relies on it, and `matched by`
  does not name it. Without an optional member in the key it is `ORM510`.
- Without `matched by`, `else discard` is `ORM314` where such an index, or a `unique` over a call, reads the position of a
  list that the insert leaves out, which is computed.
- `create`, `adopt`, `status` and `baseline` know it. An adopted index of PostgreSQL may be that of a constraint
  `UNIQUE NULLS NOT DISTINCT`, which `remove index` removes. Completion offers `nulls:` and `same`.
- The index of a `DEFERRABLE` constraint is not the declared one: `status` and `baseline` tell it, and `adopt` refuses it.
- The grammars read a name after `name:`. The Zed extension pins them, as version 0.42.0.

### Language — `any` and `all` in the `where` of an update and of a delete (104, #292)

```goql
mutation cancel_empty(owner_id: Uuid) {
  update Batch b
  where b.owner.id == owner_id
    && !any(from item in BatchItem where item.batch.id == b.id)
  set { b.status = "Cancelled" }
}
```

- It was `ORM612`. The query has the meaning, the SQL and the policies that it has in a query, on both databases, and may read
  the table that is written.
- A `when` inside it is `ORM612`, since a filter that is left out would write more rows. So stay `count` and the other aggregates,
  a collection by its name (`any(b.items)`), all of them in any other place of a mutation, and data statements of migrations.
- The message of `ORM612` in a mutation says where the two may be written. Completion offers them there, and what a query takes
  inside.

### Language — a key compared with a scalar of yours names the scalar (#240)

- `ORM634` and `ORM635` name the type of a parameter, of a member, of a session value and of a `with` binding as it was
  declared: "not a plain 'AccountCode'" for `scalar AccountCode extending String`, and no longer 'String', the type under it.
- A parameter declared with an alias is named by the scalar that the alias stands for.
- `ORM058` of a parameter assigned to a member of another type, and the hover of a parameter, name the scalar of the
  parameter too.

### Generator — the code generated beside an error of a schema has no errors of C# (#240)

- A file of a schema with an error generates none of its types, but the units that used them were generated, and the build
  added `CS0234` or `CS0246` to the `ORM` error. A query or mutation that reaches an entity or a `record` of such a file
  is now left out too, until the error is corrected, so C# of yours that calls it does not find the method. What is wrong
  with the unit itself is still told, and the units that reach nothing of that file stay.
- The same for a schema file that refers to one that is left out only because of a third file.
- A mutation that writes a collection which `ORM414` refuses no longer stops the generator (`CS8785`).

### Language — a query in a value of a mutation tells one error (#242)

- A query in parentheses where a mutation writes a value (`set`, `insert`, `else update`, `else insert`) told `ORM140`,
  and then `ORM655` and `ORM024` about what was left of the query, which advised `h.from`. Now `ORM140` alone is told.
  It is the same for an aggregate of a query, as `count(from p in Payment)`, and its `ORM612`.
- What follows the query is read on, so what is wrong there is told in the same build. A query that is still being
  written is refused as one from `(from p` on.
- An upsert is not asked for its `else` (`ORM590`) where the file ends in or right after its block and an error of the
  block was told. It is asked once that is corrected.

### Generator — two things of one name in C# leave no errors of C# in generated code (#251)

- Where a name was taken, both things were generated, and the build added `CS0101`, `CS0111`, `CS0260`, `CS0261`, `CS1503`
  and others to the `ORM` error. One of the two is generated now, until the error is corrected:
  - of queries and mutations of one name (`ORM057`), the first; one named as a member of its group (`ORM056`) or as the
    class that holds it (`ORM115`) is left out, and so is a group named as the class of the groups (`ORM054`), with its
    units;
  - an entity or a `record` gives way to the type of a group, of a key, of a binding, of a result or of the table of a
    collection that needs its name (`ORM054`, `ORM131`, `ORM343`, `ORM548`, `ORM632`), and the second of two of one name to
    the first. What refers to such an entity stays, with its key.
- A query or mutation that is left out, or that reaches an entity or a `record` that is, is not found by C# of yours that
  calls it, also where it was before. The others stay.
- A `record` named as the class of the groups of its module (`AppGroups`) is `ORM131`. It was only `CS0261`.

### Editors — a plugin of Orca colors `.goql` and `.goml` (#256)

- `tooling/orca-goodbql` is a plugin of Orca, installed from the folder, with the TextMate grammars of the repository. It
  is data only, as version 0.1.0. It does not color the SQL of `sql` blocks, nor blocks of code in Markdown or in
  the chat, and shows no errors, completion or hover.

### Migrations — `--no-build` on a binary of an older version says so (#228)

- After the packages of a project were updated and before it was built again, `goodb migration create` and `status` with
  `--no-build` ended in a `TypeLoadException` about a member of the generated code. The tool now says with which version
  the project was built, which one the tool has, and that it has to be built again.
- When a type or a member is missing because a referenced project is the older one, the message names that project and
  its version. Where the version is not known, it says that an older build may be the cause.

### Language — `ORM032` of two foreign keys names the two references (#197)

- The message about two references over the same columns whose foreign keys would have one name, or that are one
  foreign key twice, names both members and stands at the second one, no longer at the name of the entity. In a
  migration it stays at the statement.
- A reference that is one foreign key with another is no longer told to write `@foreign_key`, which `ORM625` refuses.
  When a third one over the same columns refers to something else, the message says to name that one.

### Language — `matched by` of an `update` takes a part of a reference (#226)

- `update Mark m matched by m.team.id == team, m.id == id { … } else insert …` compiles, as `matched by m.team.id` of an
  `insert` does. It was `ORM590`, "cannot take a dotted reference part", though `ORM635` advised it. A reference is
  compared by the own parts that the key has.
- What `ORM635` and `ORM636` advise in `matched by` is written with `==`, as `'m.team.id == team'`, and no longer with `=`.
- The converter of old syntax advises the same for a plain value compared with a reference there, and no longer to
  rewrite the statement as an `insert`.

### Language — the errors of a `with` are told beside those of the main statement (#227)

- A mutation whose main statement was refused told nothing of what was wrong in its `with` bindings until that was
  corrected. One build now tells what is wrong with each statement by itself, in the order of the text. Whether the value
  of a binding fits where the main statement writes it is still told once the statements are right by themselves.

### Migrations — `ORM645` says how to rename a check that has another name (#231)

- On PostgreSQL, when a check is missing and the database has one over the same column that no declaration names, the
  message also gives `ALTER TABLE … RENAME CONSTRAINT <existing> TO <declared>`, which reads no row. Goodb does not
  compare the conditions, and the message says so. A check of a scalar that several tables use needs it, as `name:`
  cannot hold the name that each of them has.
- SQLite renames no constraint, and its message is as it was.

### Migrations — a `unique` is removed before the key that gives it its name changes (#247)

- Where two `unique` of an entity are over the same references, `migration create` removes each by its name, which is made
  of the columns of the key. When the same migration changed that key in a block before, the file was refused with
  `Booking has no 'unique(room.code, day)' named "booking_room_code_day_key"`. The removal now stands first in the `declare`.
- The same holds where the reference is to the entity itself, whose `remove primary` stood before the removal.

### Migrations — an index is removed before a key that it follows through another entity changes (#248)

- `migration create` wrote a file that was refused with `Booking has no index named '…'` in two cases: the key that changes
  is that of the target of another reference, which the reference of the index shares a part with, and the target is an
  `external entity`. The removal now stands first in the `declare`, or before the external entity is declared anew. There
  it is an `alter entity` of its own, whose SQL Goodb writes. The same holds of a `unique` that is removed by its name.

### Migrations — a kept table keeps its keys over a part that is renamed (#225)

- With `Booking` kept and `unique(room.id, day)` on it, a rename of `id` in the key of `Room` removed the constraint from
  the table on PostgreSQL, and nothing said so. A primary key over such a part made the migration refused. The table now
  keeps both, over the columns that it had.
- A database that lost the constraint before does not get it back by itself: where a kept table has a `unique` over a part
  that was renamed, look whether PostgreSQL still has it, and add it with SQL if not.
- `migration create` knows the names that such a table has. It wrote an index or a constraint of another entity under a name
  that is taken, and the file was refused; it now says who has the name.

### Migrations — an external entity takes its new key right before the `declare` that follows it (#260)

- `migration create` wrote a migration that no database took where the key of an `external entity` changed together with
  something else: a table that takes another name with `@table`, a new entity, a kept one that comes back, or the policy or
  an index of an entity that is adopted. PostgreSQL refused it with
  `column "…" referenced in foreign key constraint does not exist`, and on SQLite Goodb refused it with
  `'…' is held by other columns than it was; write it with 'declare'`. The external entity now stands right before the
  `declare`. What does not refer to it comes before it, and a new entity that does comes after the `declare`.
- A file that was written before stays as it is. One that is refused so is corrected by moving the statements between the
  external entity and the `declare`: above the external entity, or below the `declare` where they refer to it.

### Migrations — what leaves an external entity does so before its key changes (#273)

- `migration create` wrote `keep` after the external entity where a reference to it, or an entity with one, left in the
  migration that changes its key. PostgreSQL refused it with `column "…" of relation "…" does not exist`, and on SQLite
  Goodb refused it with `'…' is held by other columns than it was; write it with 'declare'`. It is now written before the
  external entity.
- Where the key only took another type, as `Long` for `Int`, the file was applied, and the kept column was taken for one of
  the new type: a later `restore` left it as it was. It now widens the column.
- A file that was written before stays as it is. One that is refused so is corrected by moving the `keep` above the external
  entity, with what refers to an entity that is kept above that.
- Two cases are written as before, and may be refused: an entity that comes back from being kept without the reference, and
  an entity that leaves while an external entity, or a reference that changes its target, still refers to it. Write two
  migrations: first what leaves, and then the key.

### Indexes — a part of a reference (096, #143)

- `index(room.id, day desc)`, `postgres::index(room.id, …)` and `unique(tenant_id, room.id, where: …)` take the column that
  a reference holds for one part of its target and no other, as `unique` and `primary` do. It was refused with `ORM508`.
  `matched by b.tenant_id, b.room.id` finds such a partial unique index, migrations add, adopt, follow and remove it, and
  completion offers the part. A part that the reference does not have is `ORM031`. `include:` takes whole members alone, and
  a part there is `ORM510`.
- `insert … from row in rows matched by … else discard returning … order by row` over a partial unique index whose columns
  `matched by` gives by other names than the index could return rows out of the order of the list, where a row that met the
  index had the key of a later one.
- `create` wrote a file that does not replay (`ORM031`) where a reference stopped sharing a part that a `unique` names and
  the project has the `unique` over the member that holds it: it is removed and added now. And where the `unique` still
  names the part, `create` added the new one and then removed it, so that a second `create` had to add it again.
- `create` wrote a file that does not replay where an index changed together with a key that gives its columns, as
  `index(room, day)` to `index(room, day desc)`: `declare` now removes such an index before the key changes.

### Language — what a message advises about a rule can be written as it says (#198)

- A second primary key is advised as `'primary(a, b)'` in the `rules` block. The message asked for `@primary(a, b)` in
  front of the entity, which the build refuses with `ORM105`.
- More messages name a rule without `@`: an unknown name or a wrong database prefix in `rules`, the options `using:`,
  `include:`, `to:` and `force:`, `ORM108`, `ORM345`, `ORM361`, `ORM551`, a Bool compared in a check, and the messages
  about a `'policy'` that SQLite cannot hold, at run time and in migrations. A member annotation keeps its `@`.
- After the name of an entity, `alter entity` or `record`, an annotation that is no rule is no longer sent to `rules`,
  and a rule after `alter entity A` is refused once.
- A rule before an entity whose parenthesis is never closed is named without `@`.

### Migrations — a rename between the two sides of a shared part is planned (#191)

- A file that changes a shared part on the target, renames the reference, its target or a part of the key, and then
  changes the shared part on the owner was refused with `ORM243`, "`'student' is held by other columns than it was`",
  where the part was in the primary key of the target. The reference is now followed through the renames, and its columns
  keep their values.

### Break — a project says its databases in `GoodbDatabases` (095)

- A project with `.goql` files writes `<GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>`, or one of the two, in its
  `.csproj`. Without it the build stops with `ORM680`, which shows the line to paste. For what a project had until now
  without the property, write both.
- `GoodbDatabase` (077) is `ORM681`: write `<GoodbDatabases>PostgreSql</GoodbDatabases>` in its place.
- `Sqlite` alone is a value too. `goodb migration` over PostgreSQL is then refused, and `ORM116` is not told. `ORM032`
  compares the names of SQLite, so two tables may each have a constraint of one name.
- A project of `Sqlite` alone is not told the limits of PostgreSQL either: columns that differ after 63 bytes
  (`ORM013`), longer names of functions (`ORM370`), foreign keys (`ORM625`), extensions (`ORM386`) and roles (`ORM520`),
  the names of policies (`ORM359`, `ORM522`), a `JsonText` in an index (`ORM508`), and a module or a table in the schema
  `goodb` (`ORM236`).
- In a project of one database, `goodb migration create` names `sql` blocks alone, with no prefix, in a `declare` and in
  what it says of an adopted policy. For SQLite alone it says nothing of an adopted policy.
- The value may stand over several lines, and `;` may be written `%3B`, in the editor too. `goodb-language-server` reads
  it from `Directory.Build.targets` too.
- `goodb migration rebase` and `lock` read the property of the project in the current folder too, as the other commands
  do. Without a project, a command for a SQLite database takes the migrations as those of SQLite alone where only a
  limit of PostgreSQL is in the way.
- What a project of SQLite alone is told of row locks (`ORM494`, `ORM654`) and of a write in parts (`ORM585`) goes by the
  property, and no more by the providers that it references.
- With one database the SQL of a unit is a constant, without a choice at run time. With both, the SQL of each is in a
  file of its own beside the one of the methods (`AppQueries.app.PostgreSql.g.cs`), for bindings too.
- The build, `goodb` and `goodb-language-server` read the property alike. Applied migrations replay to the same text and
  the same `migrations.lock`.

### Break — `PreparedStatement` is called `SqlStatement` (095)

- `Goodb.Abstractions.Querying.PreparedStatement` is `SqlStatement`, with the same members. It holds a text and its
  parameters and prepares nothing. In code of your own that builds statements, replace the name; there is no alias.
- In a file with `using Npgsql`, the old name gives `CS0122` ("inaccessible due to its protection level") and not "not
  found", because Npgsql has an internal type of that name.
- The guide of sessions says how Npgsql prepares statements, and what to look at behind PgBouncer.

### `view`: a query that the database keeps (#211)

- `view Name { from … select { … } }` declares a view, whose members are those of its `select`. Queries, `stream query` and other
  views read it as an entity. It is not written to, and nothing refers to it (`ORM689`); what a view may not hold is `ORM688`.
- PostgreSQL makes it `WITH (security_invoker = true)`, so the policies of the tables under it hold for who reads, and needs
  version 15: `EnsureCreated`, `apply` and a script refuse an older server (`ORM690`). `EnsureCreated` makes the views after the tables.
- **Migrations**: `create view`, `alter view` and `drop view`, which `create` writes. `apply` and `script` drop the views that are in
  the way of a table that changes, and make them again; on PostgreSQL with their owner, privileges and comments.
- `status` tells a view that is missing, or is not what the migrations made (`ORM691`), and warns of one with another query.
  `baseline` refuses when one is missing.
- The Tree-sitter and TextMate grammars read `view` in `.goql` and in `.goml` files. The plugin of Orca, 0.2.0, colors it.

### Language, migrations — `external view`, a view that the project does not make (099, #262)

- `external view Name { members }` declares the columns that are read of a view which something else makes, a materialized one too. It
  is read as a `view` is. It has no key, and is never written, made, altered or dropped. Its members take `@column` and
  `@postgres::column_type`, and `@table("…")` stands before it.
- **Break: an `external entity` over a view is refused.** `apply`, `status` and `baseline` say `ORM436`, with what to write. Before:

  ```
  @table("shop_revenue")
  external entity ShopRevenue { shop: Uuid @primary; total: Decimal }
  ```
  ```csharp
  var revenue = await session.GetAsync(new ShopRevenueKey(shop));
  ```

  After:

  ```
  @table("shop_revenue")
  external view ShopRevenue { shop: Uuid; total: Decimal }

  query shop_revenue_by_shop(shop: Uuid) { from r in ShopRevenue where r.shop == shop select r }
  ```
  ```csharp
  var revenue = await session.ShopRevenueByShop(shop);
  ```

  Then `goodb migration create` writes the `external view` in a new migration. The files that are applied stay as they are.
- **Migrations**: `external view …` declares it whole and runs nothing, also in place of an `external entity` or a `view` of its name.
  `drop view …` forgets it. `adopt view …` takes it as a `view` of the project: `apply` refuses it (`ORM691`) when the view of the
  database is another one, and gives both queries.
- `apply`, `status` and `baseline` check that it is a view with the declared columns (`ORM436`). On PostgreSQL `status` warns when it
  reads a table with row level security through a view without `security_invoker`, or through a materialized one.
- The Tree-sitter and TextMate grammars read `external view` and `adopt view`. The Zed extension pins them and those
  of `view`, as version 0.40.0.

### Language — messages about a rule name it as it is written (#133)

- A refusal inside the condition of a rule (an aggregate, a function, a value of the session) says `'check'`, `'index'`,
  `'unique'` or `'policy'`, and no longer `'@check'`, `'@index'` or `'@policy'`. A member annotation keeps its `@`.
- So do the syntax errors of a rule, a rule written twice and `ORM109`, whose example is now `policy(…)`.
- `ORM501` for `@check` or `@index` left in front of an entity or after its name shows `rules { … }`, and after `add`
  the bare rule.
- A rule that was left outside `rules`, before an entity, after its name or in a change of a migration, is named the
  same way. So is one that a migration cannot `remove`. After `alter entity A`, which has no `rules` block, the message
  says that a rule is changed by `add` and `remove`.

### Foreign keys — checked at the end of the transaction: `@checked_at(commit)` (097, #145)

- `captain: Player @checked_at(commit)` makes the foreign key of a to-one reference `DEFERRABLE INITIALLY DEFERRED`, on
  both databases, so two entities may need each other when both rows are written in one transaction or `atomic` block.
  Before, one of the two references had to be optional. `commit` is its only word (`ORM684`), and with
  `@when_deleted(restrict)`, which is always checked at once, it is `ORM685`.
- A key that is not satisfied fails the commit: `CommitAsync` throws the exception of the driver and the transaction
  ends with nothing kept, on SQLite too, which leaves it open by itself. Without a transaction the statement fails.
- `create` writes the change of it as an `alter` of the member. PostgreSQL alters the key, reading no row, and SQLite
  rebuilds the table; no row is lost. `baseline` and `status` tell a key that lacks it (`ORM598`), and, as a remark, one
  that is deferred where the schema does not say so. What `ORM598` tells to run alters a key where only the time
  differs, and says what a key that is made again would lose of the one of the database. A migration that alters a table
  after it wrote rows has them checked first on PostgreSQL (`SET CONSTRAINTS ALL IMMEDIATE`); a schema without the
  annotation gets no such statement.
- Completion, hover and the grammars have it.

### Migrations — a `declare` as the second side of a shared part finds the foreign key of the schema (#193)

- On PostgreSQL, when a statement changed a shared part on the target and a `declare` changed it on the owner, and the
  part was not in the primary key of the target, `apply` put a foreign key of one column (`enrollment_student_id_fkey`)
  in place of the one of several before the SQL of the `declare` ran. SQL that dropped the key of the schema failed, and
  the other key stayed in the database. The key of the schema now stays until the SQL runs. When the part takes another
  type, `apply` drops the key before, as it did, and makes no other.
- A database that such a migration ran on may still have that key of one column. Drop it by hand.
- A `declare` that is not applied yet and drops `enrollment_student_id_fkey` for that reason has to drop the key of the
  schema instead, with `IF EXISTS` where the part takes another type.

### Language — `value as Type` says another type for a value (#149)

- `as` was only for a value inside a `Json`. It now takes a number to a wider one, a `Short`, an `Int`, a `Long` or a `Uuid`
  to `String`, a `String` to a number, a `Uuid`, a `Bool` or a `Date` (null when the text is not one), and a `scalar` to its
  base and back. No cast fails when the statement runs, and both databases give the same.
- Any other pair is `ORM668`, which says what to write, and a cast to the type that the value has is `ORM669`. `ORM675` stays
  for a whole `Json`, a `JsonText` and a collection.
- The grammars read `as` after any value, with a type of another module too. The Zed extension pins them, as
  version 0.37.0.
- Completion offers no member of the primary key in the block of `else update`, where it is refused (`ORM592`).

### One list from several queries: `from e in (…) also (…)` (#136)

- A query in parentheses is a source of the main `from`, and `also` adds the rows of another one. What follows applies
  to all of them, in one statement: `from e in (from p in Payment select { p.day; p.amount }) also (from r in Refund
  select { r.day; r.amount }) order by e.day take 20 select e`. Equal rows stay; `select distinct` removes them.
- The members are matched by name. `reason = null` in one query makes the member optional in the list. Members that do
  not match are `ORM686`, and a query that selects anything but named values is `ORM687`.
- A `let` of a query in parentheses may stand before the main `from`: `let paid = (…) from e in paid also refunded`.
- `also` is not reserved. The grammars of the editors, the completion and the hover know the new source. The Zed
  extension pins the grammars, as version 0.38.0.

### Migrations — a shared part that changes on both sides is planned (#162)

- A file that changes a shared part on the target and then on the owner was refused with `ORM243`, "`'student' is held
  by other columns than it was`", where the part was in the primary key of the target. Between the two statements the
  reference keeps the columns that it had.
- A reference `by (code)` to a part that a later statement of the file adds was refused with `ORM243`, "`'room' does not
  widen from Int to String`". Its column and its foreign key are those of `code`.

### One foreign key written twice is `ORM032` (#190)

- **Break.** Two references with the same target, key of it and columns, as two `Student by (id shared with n)`, are
  one foreign key twice, which PostgreSQL refuses when the table is created. The build now says so, in the same cases
  as for two keys of one name that refer to other things. Remove one of the references, or give each its own columns.

### Two foreign keys over the same columns that refer to other things are `ORM032` (#178)

- **Break.** Two references that are over the same columns and refer to other things derive one foreign key name,
  which PostgreSQL refuses when the table is created. The build and `goodb migration` now say so, unless
  `GoodbDatabases` is `Sqlite` alone. Name one of the keys
  with `@foreign_key(name: "…")`, or keep one of the two references.

### Migrations — `status` and `apply` ask PostgreSQL for the columns of a table in one query (#184)

- To find a table or a column that the database lacks (`ORM665`), they asked once for the table and once more for each
  column. Now they ask once for each table, as on SQLite, which matters on a database that is far. What they say is the
  same.

### Errors — a part of a reference says how it is shared (#144)

- `contract.id shared`, and `contract.id shared with contract.id`, are one `ORM628` that says what to write: `contract
  shared` (or `contract shared with <reference>`) where the owner has a reference to the same entity, and otherwise
  `contract.id shared with <value member>`. `ORM351` adds the same where the name after `with` is a reference of the
  owner, or no value member while there is a reference to share whole. A `.goml` file gets this advice on `ORM351`
  alone: its `ORM628` says what was refused and no way to share.
  No syntax is new.

### Foreign keys — the name of the key of a reference: `@foreign_key(name: "…")` (091)

- `student: Student @foreign_key(name: "fk_booking_student") @when_deleted(delete)` names the foreign key of a to-one
  reference, as written, in the DDL of both databases, in migrations and in what `baseline` and `status` say. Without it
  the name is `{table}_{column}_fkey`, as before. It goes after the key: `room: Room by (tenant_id shared, code)
  @foreign_key(name: "fk_booking_room")`. On PostgreSQL, a name that is given, changed or removed renames the key; on SQLite
  it is written when the table is next written again.
- `ORM625` (something else than one name), `ORM626` (a value, a collection or a scalar), `ORM627` (an `external entity`);
  `ORM032` counts the name. `@foreign_key(…) -> Target(…)` in front of an entity stays removed (`ORM105`).
- On PostgreSQL, a migration finds the foreign key that it drops or renames by its columns and its target, in any order, and
  no more by its name alone, which may be that of another key. Where a database has no such key, a rename fails and a drop
  has nothing to do.
- Completion offers it on a reference, with `name:`, and hover explains it.

### Fixed — a long chain of operators ended the compiler (#202)

- An expression of some 430 operators or `.Trim()` one after another, fewer than the 512 levels that are allowed, could
  end the build with a stack overflow, where the generator ran for the first time in its process and on a thread with a
  stack of 1 MiB. It now builds, and a longer one gets the error of the limit, which is the same.

### Fixed — a member of a group key that stands for two parts of the key of a reference (#181)

- After `group e by e.project into g`, where `Project` has `org: Org by (a shared with t, b shared with t, c)` in its
  key, `g.project.org` is the whole key of `Org`, with `t` as `a` and as `b`. It was refused with `ORM342`, as if `b`
  were missing.

### Fixed — a reference inside a group key that shares a part with another member of the key (#165)

- After `group e by e.project into g`, where the key of `Project` is `(tenant_id, org, no)` and `org` is
  `Org by (tenant_id shared, code)`, `g.project.org` is the whole key of `Org`, to select, compare and order by. It was
  refused with `ORM342`, as if `tenant_id` were missing. A key of which a part is really missing still is.

### Language — a short form for an aggregate of one member (087, #125)

- `sum(c.orders.each.total)` is `sum(from o in c.orders select o.total)`, and so are `average`, `min` and `max`. The
  collection is one of a row, a `let` that names one, or a group (`sum(g.each.total)`). The SQL, the types and the values
  are those of the long form, which stays as it is; `tooling/convert-annotations` changes neither.
- Use the short form for one member of every item, and the long form for a `where`, a calculation for each item, a path, a
  method or `distinct`.
- **A key of a group cannot be named `each`** (`ORM644`); write `by other = o.each`. `each` is free as any other name.
- **Diagnostics & editors:** adds `ORM640`–`ORM644`, which show the form to write. In the four functions, completion offers
  `each` and `each.member` after a collection, with the members that the function takes. Both grammars read it as before.

### Migrations — the commands of a message carry `--history-schema` and `--migrations-dir` (#167)

- A command that a message of `goodb migration` tells to run now repeats the `--history-schema` and `--migrations-dir`
  of the command in use, where it takes them. Copied without them, `mark --forget` acted on the default history, which
  in a shared database may be that of another application. `--connection` is not repeated. The statements that a
  refused run, `mark` or script cites are left as they are. Not covered: the `Run:` statements that `status`,
  `baseline` and `apply` give for what a database lacks, and the error text of the database, which may quote anything.
- The `ORM246` that a PostgreSQL script raises carries the two options when the script was made with them.
- The refusal of `mark --forget` writes out the `mark` commands to run.
- `ORM246`, `ORM418` and the warning of JSON migrations give their command whole, from `goodb`, and the SQLite note of
  `script` writes out `mark <name> --applied`.

### Language — the first rows of each key, `pick n per key` (#137)

- `order by p.since descending, p.id pick 1 per p.product` keeps, of the rows of each key, the first ones in the order before it,
  on PostgreSQL and SQLite. A `where`, an `order by`, a `skip` or a `take` after it holds for the chosen rows. Before, it took SQL
  by hand, or reading every row.
- Without an `order by` before it, it is an error (`ORM667`). `pick 2` without `per`, `take 2 per x`, and a key that cannot be
  compared are `ORM679`, which shows what to write. `pick` and `per` stay free as names.
- Completion offers `pick` after an `order by`. The grammars read it, and the Zed extension pins them, as version 0.35.0.

### Language — the day of a `DateTime` in a time zone (#150)

- `s.sold_at in zone tz` is the `LocalDateTime` that the clocks of a place show at an instant. The zone is a literal, a
  parameter, a member or a value of the session, and a name of IANA. An unknown literal is `ORM677`.
- A value that is no name of IANA is refused on both databases: PostgreSQL would read `-03:00` with the sign the other
  way round. So are the files under `posix/` and `right/`. Where the zone is a parameter or a value of the session, an
  offset, a text of POSIX or an abbreviation throws `TimeZoneNotFoundException` before anything is sent. Such a text in
  a column, in an expression or in a `with` binding, or a name that the database does not know, is refused no later than
  by the statement that uses it. A constant that is no name is `ORM677`.
- `LocalDateTime` has the members `date`, `time`, `year`, `month`, `day` and `hour`, and `Date` has `year`, `month` and
  `day`. A `DateTime` has none: `s.sold_at.date` is `ORM678`, which shows `in zone`.
- `zone` is a word only after `in` and before a value. A list parameter of that name is read as before.
- On SQLite the provider registers `goodb_in_zone` and `goodb_time_of_day` on every connection. The rules of the zones are
  those of the machine, so an image without `tzdata` has none.
- **Editors:** the Tree-sitter and TextMate grammars, completion, hover and semantic tokens know the form. The Zed
  extension pins the grammars, as version 0.36.0.

### Editors — completion offers no second item on the line of another (#150)

- In a shape, a projection, the key of a `group`, `returning`, `insert` and `set`, completion offered the next member on
  the line of the one before it with no `;` between them, which the build refuses with `ORM655`. It now offers there
  only what goes on with that item, as `as` after `e.payload["v"]` or `into` after a nested object.

### Migrations — a `declare` names the columns that take a new type (#130)

- The comment that `migration create` writes over a `declare` lists each column whose type or size it changes, with its
  table and the type it gets, for each database of the project. The copies are among them: references, collection tables
  and what refers to these. Nothing told of them, so SQL written for the named member alone left them as they were.

### A scalar declared with two bases is reported at its declarations (`ORM660`)

- Files of one module that declare a `scalar` over different base types, none with `@csharp` (that is `ORM397`, as before), now get `ORM660` at every declaration, also when
  nothing uses the scalar. Before, the error was `ORM001` (unknown parameter type) or an ambiguous name at whatever used
  it. A project that built with such a scalar, because nothing used it or because each file used it only in its own
  members, no longer does: give every declaration the same base.

### Migrations — `status` says what table or column is not there (`ORM665`, #151)

- A table or a column of the applied migrations that the database lacks makes `status` end `Diverged`, with one line for
  each table that names the migration that made it. Nothing else is said of what is not there. Before, such a table was
  told by its policies and indexes, or not at all. A history recorded by `mark --applied` over a database without the
  table is now `Diverged`. `apply` says the same as a note.

### Migrations — `mark --converted` records converted files again (#134)

- `goodb migration mark --converted` writes the new hash of every applied migration whose file has another one, in one
  transaction, where the SQL of the file is the SQL that the history says ran. Order and dates stay, and nothing is
  pending at any moment. A real change is refused with nothing written, and so is a database with no migration history. A
  record without SQL (`mark --applied`, `baseline`) is taken only by name, with `--accept`. `mark --forget` and
  `--applied`, one by one, stay for the rest.

### Converter: a check with a list stays in `rules`

- `tooling/convert-annotations` no longer moves a `check` of two members to one of them when its condition has a list
  (`state in ["a", "b"] || ended_at is null`). In GoodbQL (a `.goql` or `.goml` file, or a block of Markdown), a
  new `rules` block of an entity written in one line goes in lines of its own.

### Migrations — a shared member does not leave an entity that is kept in the same file (#108)

- `alter entity Booking { drop room_number; }` followed by `keep entity Booking`, where `room` shares `room_number`, is
  `ORM351` at the `drop`, which says to write `drop room` first. It planned a column that the entity never had, which
  `apply` refused with `ORM243` or `ORM244` over a table with rows. `keep room_number` is refused the same way, as is a
  change that leaves the member unable to hold the part, such as `alter tenant_id: Int?`.
- `alter entity Booking { drop tenant_id; keep room; }` is refused too: it was accepted, and kept `room` under the
  columns of a reference that shares nothing. Write `keep room` first.
- **Break**, for a history that has one of these: `apply` took them over a table without rows, and the last one always.
  It is refused now when it is read, so the file has to be corrected. A database that applied it before may still have
  the column that was made (`room_id`), for `sql` to drop.

### Fixed — completion leaves out the other kind of time in a comparison (#99)

- In `a.at == |`, `| == a.at` and `a.at == b.|`, a parameter or a member of the other of `DateTime` and `LocalDateTime`
  is no longer offered, which the build refuses with `ORM048`. A `scalar` over one of them counts as it. A function that
  gives the other kind, as `std::now()` does for a `LocalDateTime`, is left out too, also where a value is assigned. After
  `std::` and `session::` all are still offered.

### Editors — completion inside a collection with an open parenthesis (#129)

- In `List<|>(`, with the parenthesis not closed, completion no longer takes what a later declaration says for an option
  of the collection, so entities are offered again. A table whose name is that of an option, as in `table: "value"`,
  is no longer read as that option.

### Language — a clause may follow a `let` on the same line (#132)

- `from e in Item let n = e.id where n > 0 select e` needs no `;` before `where`, as clauses need none after any other
  clause. Two `let` on one line still take a `;` between them (`ORM655`). Every file that was right stays right.
- `tooling/convert-annotations` puts a `;` only between two `let` on one line, and leaves those that are there. The
  Tree-sitter grammars follow; they do not mark the missing `;` between two `let`, which the build reports. The Zed
  extension pins them, as version 0.33.0.

### Diagnostics — a type named like the record of the session values (#110)

- An entity or a record named `{Module}SessionValues`, in a module that declares a `session` value, is `ORM131`, at its
  own name. It stopped the generator (`CS8785`), so nothing of the project was generated. The same is said of two
  modules whose records come to one name, as `app_x` and `appX` in one folder. A name that differs in case alone is
  accepted.

### Diagnostics & docs — sharing a target reference part with a plain member

- **`ORM351` dotted-part hint:** when a `by (…)` reference tries to share a target reference part with a compatible plain
  owner member (e.g. `year shared with year_id` where the target has `year: Year`), `ORM351` now suggests writing the dotted
  part (`year.id shared with year_id`). The references guide and `llms.txt` document this form, and completion in
  `by (…)` offers the dotted part and, after `year.`, its name.

### `mark --forget` keeps the history usable

- `goodb migration mark <name> --forget` is refused when the history that would be left does not replay. It names the
  migrations recorded after that one, and they are forgotten first, from the last one back.
- `ORM242` no longer tells to create the database again: it tells how to record the history again, or, when the
  database ran migrations in another order than the files, to put the files in that order.

### Fixed — a refused reference is reported alone (#139)

- A reference that the schema refuses, as one with a wrong part in `by (…)`, no longer stops the generator (`CS8785`)
  when a unit writes or reads its entity, and no longer adds errors that only follow from it, as `ORM028` for a member
  that is declared once. The other errors of such a unit are still reported, unless it names the reference itself.
  A unit that goes through a reference to an entity without a key is still told so (`ORM098`).

### Language — grouping with `group … by … into g` (087)

- **`group <rows> by <key>, … into <name>`:** groups rows by one or more keys and binds the grouped rows to `<name>`,
  compiling `GROUP BY`, `HAVING` (from post-group `where`; no `having` keyword), `FILTER (WHERE …)`, and
  `COUNT(DISTINCT …) FILTER (WHERE …)` into one statement on both PostgreSQL and SQLite.
- **Aggregates over groups:** `g` exposes its keys (`g.shop`) and is passed to the aggregate functions (`count(g)`,
  `any(g)`, `sum(from x in g select x.total)`, `all(from x in g select …)`, `count(from x in g where …)`,
  `count(from x in g where … select distinct x.customer)`). Grouping by a to-one reference exposes its typed entity key
  from 086 (`g.shop` projects `ShopKey`, compares with keys of the same type via `==`/`!=`, exposes parts such as
  `g.shop.id`, and reports `ORM634` against plain scalars); `group { o.total; c.rate; net }` keeps members from joins,
  `left join`, or pre-group `let` bindings (a kept reference holds its typed key value). Works in parenthesized
  subqueries, `stream query`, `into`, optional `when`, policies, and session values; `Decimal`, `DateTime`, text, and
  `null` keys group identically on PostgreSQL and SQLite; `group` and `by` remain unreserved names.
- **Diagnostics & editors:** adds `ORM615`–`ORM619`, updates `ORM491` for row locks with `group`, and removes grouping
  from `ORM140`. Tree-sitter (`goodbql`, `goml`), TextMate, Zed highlight queries, completion (`g.` offers only group
  keys; `from x in g` offers kept members), hover, and semantic tokens support `group … by … into g`. The
  Zed extension pins the grammars, as version 0.34.0.

### Editors — completion after a list that is not closed (#124)

- A list in brackets that is not closed yet no longer takes the next assignment for part of itself: completion there
  offers the same names as when the list is closed.

### `ORM036` says how to write a table whose key is its reference

- A reference that is the only member of a key is told the form that works, with the names of the schema: the members to
  declare as the key, and the reference `shared with` them. An optional reference in a key has a message of its own.

### Break — entity key parameters, key comparisons and projections, and writing by key or parts (086, part 3)

- **Entity key parameters (`ORM553` removed):** any entity with a primary key or an unconditional `unique` can now type
  a unit parameter or a `record` member: `student: Student` → `StudentKey`, `room: Room by (tenant_id, code)` →
  `RoomByTenantIdAndCode` (both `optional` and `?` work). Writing `shared`, malformed `by (…)` syntax, or `by (…)` on
  a non-entity or non-matching key reports `ORM633`.
- **Break (typed key comparisons & projections):** `==` and `!=` compare keys of the same type (`b.student == student`,
  `b.room == room`). Comparing a reference directly with a plain scalar value is now `ORM634` (name the key part,
  `b.student.id == id`, or declare the parameter as `Student`); comparing incompatible key types is `ORM635`.
  `select b { id; student }` and `select { b.id; b.room }` project typed keys directly (`StudentKey`,
  `RoomByTenantIdAndCode`, nullable when optional). Reading a held key part (`b.room.code`) reads the row with no join;
  reading another member (`b.room.name`) joins over every pair of the key; backlink collections (`bookings: Set<Booking>`)
  correlate over every pair of the reference's key, including on keyless entities with an unconditional `unique`.
- **Break (writing references by key or by parts):** assigning a plain scalar value or a mismatched key type directly to
  a reference (`b.student = student_id`) is now `ORM635`. Pass a typed key (`b.student = student`, `b.room = room`,
  writing own columns and checking shared parts via `SharedPartMismatchException`), or assign explicitly by own parts
  (`b.room.code = code`). Assigning a shared part (`b.room.tenant_id = …`), omitting an own part, mixing whole and part
  assignment, or assigning directly to an all-shared reference (`b.room = r`) is `ORM636`.
- **Break (`insert` `with` bindings hold `<Entity>Key`):** a `with` binding of an `insert` without `returning` now holds
  `<Entity>Key` (primary key) for single-column PKs as well as composite PKs. Assigning that binding to a reference that
  points `by (…)` another key is `ORM637` (take the referenced part with `returning r.code` and assign
  `b.room.code = code`); comparing or assigning it to a plain scalar column requires an explicit `returning x.id`.
- **Break (`.goml` data statements writing or comparing a reference):** assigning a plain literal to a reference
  (`insert Task t { t.id = 1; t.boss = 1 }`) or comparing a reference with a literal (`where t.boss == 1`) in a `.goml`
  data statement is now `ORM239` — also in already-applied migrations, which stops `status`, `create`, and `apply` until
  updated to assign or compare by part (`t.boss.id = 1`, `t.boss.id == 1`; `t.boss = null` stays valid for optional
  references). `tooling/convert-annotations` rewrites single-own-part reference writes and comparisons in `.goml` data
  statements using the migration folder's schema (and notes any that must be rewritten by hand). After converting applied
  `.goml` files, run `goodb migration lock`, then on each database run `goodb migration mark --converted`, with no
  `apply` before it ("Upgrading Syntax In Applied Migrations" in the migrations guide).
- **Grammars & editors:** Tree-sitter (`goodbql`), TextMate (`goodbql`), completion (single-PK and alternate-key entity
  parameters/records, `by (…)` key parts without `shared`, dotted assignment `b.room.<part>`), hover, and go-to-definition
  support the new parameter and part-assignment syntax. The Zed extension pins the grammars, as version 0.32.0.

### Migrations — `status`, `apply`, and `baseline` report missing constraints (`ORM645`)

- `goodb migration status` now checks the live database catalog for every constraint declared by the applied migrations
  — primary keys, `@unique`, checks (`@check`, `@one_of`, `@length`, `@min`, …, `@postgres::check`, `@sqlite::check`),
  and foreign keys (with or without `@when_deleted`), on managed entities and collection tables (`external` entities are
  left out) — and reports each missing constraint as `Diverged` with diagnostic `ORM645` and the PostgreSQL
  `ALTER TABLE … ADD CONSTRAINT` statement or SQLite table-rebuild instructions that add it. `apply` and `baseline` report
  the same findings as warnings/notes without refusing. The constraints of a table that is not in the database are left
  out, and `status` does not say that the table is missing.
- Primary keys and `@unique` are matched by their columns in order, and foreign keys by their local columns, target
  table, and target columns, so a matching constraint under another name is not reported missing. Checks are matched by
  name alone (their expression text is never compared), and a missing check notes how to pin an existing one with `name:`.
- On PostgreSQL, all live tables are inspected in a single catalog query, and a constraint that exists as `NOT VALID`
  produces a warning (failing `status --strict`) with `ALTER TABLE … VALIDATE CONSTRAINT`.
- **Diagnostics:** added `ORM645` (constraint declared by the applied migrations is missing from the database). Existing
  foreign keys with a different delete rule or referenced key continue to report `ORM598`.

### Break — typed entity keys in C#, `<Entity>Key`, `<Entity>By<Parts>`, and `GetAsync` (086, part 2)

- **Break (typed key structs on every entity):** every entity with a primary key now gets a generated
  `readonly record struct <Entity>Key(…) : IEntityKey<Entity>` (including single-column primary keys, e.g.
  `StudentKey(Guid Id)`). Every alternate unconditional `unique` constraint that does not hold the whole primary key
  gets `<Entity>By<Parts>(…)` (PascalCase parts joined with `And` in constraint order, e.g.
  `RoomByTenantIdAndCode(Guid TenantId, string Code)`). When a `by (…)` key holds the whole primary key (such as
  `unique(tenant_id, id)` on a single-PK `Student`), its C# type is `<Entity>Key`.
- **Break (entity reference properties & entity JSON shape):** to-one references on generated entities now hold the
  typed key directly (`public required StudentKey Student { get; init; }`,
  `public RoomByTenantIdAndCode? OptionalRoom { get; init; }`, including all-shared references). The former `<Ref>Id`
  and `<Ref><Part>` properties are removed, and there is no implicit conversion from raw values. `booking.Room.Code`
  compiles on both the entity and a shaped query result, while `booking.Room.Name` compiles only on the shape.
  Serializing an entity to JSON changes with the properties: `"studentId": …` becomes `"student": …`, and the separate
  parts of a composite or alternate reference key (`"roomTenantId"`, `"roomCode"`) become one JSON object
  (`"room": { "tenantId": …, "code": … }`).
- **Break (`GetAsync` takes a typed key):** `ISession.GetAsync<TEntity>(object key)` is removed. Call
  `session.GetAsync(new StudentKey(id))` — the entity type is inferred from the key type, using a generated zero-boxing
  extension overload in the entity's namespace (`{Module}KeyExtensions.GetAsync`) and a generic `IEntityKey<TEntity>`
  fallback (`SessionKeyExtensions.GetAsync<TEntity>`) for cross-namespace and generic callers.
- **AOT-clean JSON converters:** every generated key struct carries a nested, reflection-free
  `System.Text.Json.Serialization.JsonConverter<T>`. Single-part keys serialize as their scalar JSON value (and support
  dictionary property names); multi-part keys serialize as JSON objects honoring `PropertyNamingPolicy` and
  `PropertyNameCaseInsensitive`. Numeric key parts honor `JsonSerializerOptions.NumberHandling`
  (`AllowReadingFromString`, `WriteAsString`, and `AllowNamedFloatingPointLiterals`) for keys of one and several parts.
  When using `[JsonSerializable]` in a `JsonSerializerContext`, place the `.goql` schema in its own class library
  project referenced by the app project (or use the underlying scalar value such as `booking.Student.Id` on same-project
  DTOs), because Roslyn source generators in the same project cannot see each other's generated types.
- **Diagnostics:** added `ORM632` when a generated key type name (`<Entity>Key` or `<Entity>By<Parts>`) collides with
  another entity, record, key type, or member name in the same namespace (`ORM343` stays for composite-PK entity
  collisions; `ORM028` reports two parts of a primary or alternate key sharing one C# name and omits the key type).

### Runtime — `DuplicateKeyInListException` for duplicate keys in list upserts

- `DuplicateKeyInListException` (`Goodb.Abstractions.Sessions`) is now thrown on both PostgreSQL and SQLite whenever a
  list upsert (`insert … from … in … matched by … else update`, with or without `if`, `returning`, `order by row`,
  `else discard`, `else keep`, or a partial unique index) receives two items with the same conflict key. It exposes
  `Entity` (`module.Entity`), `Members` (the `matched by` members), `Position` (the zero-based index of the second item
  when reported by the database marker, or `null` when PostgreSQL raises `21000` directly), and the provider exception
  as `InnerException`; its message names the entity, members, parameter and position without any data value.
- **Breaking**: a program that catches `DbException` (or `PostgresException` / `SqliteException`) for a duplicate key in
  a list upsert stops catching it and has to catch `DuplicateKeyInListException` instead (with the provider exception
  available on `InnerException`).
- Plain list `insert` keeps the provider unique-violation exception, and PostgreSQL `21000` errors from other causes
  (subqueries, functions, triggers, or other statements in a batch) remain `PostgresException`.

### Packages — the mark of Goodb as their icon

- Every package has an icon, the mark of Goodb, the `goodb` tool and the language server included.

### Break — an empty `returning { }` projection

- **Breaking**: `returning { }` in a mutation (`insert`, `update`, `delete`, or inside `with`) is a syntax error
  (`ORM001`). Name at least one member, or write `returning a` for the whole entity.

### Editors — completion between the parentheses of an annotation

- Completion inside an annotation or a rule (`@max_length(…)`, `@column(…)`, `@default(…)`, `check(…)`, `index(…)`)
  offers only what the build takes there: no member of the entity where a number or a text is written, no function after a
  value that is complete, and nothing that a `record` or a `scalar` refuses. It now offers the values of `language:`,
  `using:` and `force:` too.
- An index with `where:` or `include:` over a collection of a `record` is `ORM413`, and no longer `ORM624`, which asked
  for a `rules` block that a record does not have.

### Rules of an entity — `ORM501` shows the rule without `@`, and nothing is offered in a removed annotation

- `ORM501`, for SQL that is written without quotes in a rule or in `index(…)`, shows the example as a rule is written
  today, without `@`: `check("length(code) = 11", language: "sql", name: "code_length")`, and the same for `index`. A
  missing `)` of a check inside `rules` names `check(`, without the `@`.
- Completion offers nothing inside a removed annotation in front of an entity, an abstract entity or a trait
  (`@index(…)`, `@unique(…)`, `@primary(…)`, `@check(…)`, `@policy(…)`): what is written there is `ORM105`.

### Editors — completion inside the type of a collection

- Completion inside `Set<…>`, `List<…>` or `Map<…>` takes the options only from the parentheses of that collection.
  Before, a `@table(…)` further down the file hid every entity there, and could offer a `record` to a collection without a
  table.

### Break — a new line ends an item (090)

- **Break (line-ended items in `.goql` and `.goml`):** a new line now ends each item — top-level declarations, entity and
  record members, rules in `rules { … }`, `let` clauses, mutation assignments (`insert`, `set`, `else update`, `update …
  matched by`), fields of `select`/`returning`/shapes, and migration statements. Write `;` only between two items on the
  same line (`ORM655` when two items share a line without `;`). A trailing `;` at the end of a line stays accepted so
  existing applied `.goml` migrations keep their hashes without change.
- **Break (commas only in lists, `ORM656`):** commas are now accepted only in lists (`( … )`, `[ … ]`, `order by`,
  `matched by`, `for update of`, `extending`). A comma between items inside `{ … }` (projections, shapes, `returning`,
  entities, records, rules, assignments) is refused with `ORM656`.
- **Break (top-level annotations stay on their line):** for declarations without a body (`module`, `scalar`, `session`,
  `function`, `postgres::extension`), annotations belong on the same line; an `@` starting a later line belongs to the
  declaration below (such as `@table("…")` before `entity`). Member annotations inside an entity may still continue on
  indented lines starting with `@`, and expressions continue across lines inside `( … )`/`[ … ]` or across operators and
  `.`/`?.`/`by (`.
- **Authoring & diagnostics:** `goodb migration create` and build diagnostics now emit line-ended GoodbQL and GoML without
  trailing `;` (using `; ` only between items on one line, such as inline `record { a: Int; b: String }`).
- **Converter & tooling:** `tooling/convert-annotations` removes trailing `;` at end of line, replaces commas inside
  `{ … }` with `;` or new lines, and inserts `;` where two items shared a line without one across `.goql`, `.goml`, C#
  strings, and Markdown idempotently (preserving comments and `sql { … }` blocks). A `.goml` file that would only lose
  `;` at the end of a line or before `}` stays byte for byte, so it keeps its hash. Both Tree-sitter grammars (`goodbql`,
  `goml`, with external line-end scanners), TextMate grammars, and `Goodb.LanguageServer` (diagnostics, hover, semantic
  tokens, completion) support the new rules. The Zed extension pins the grammars, as version 0.31.0. For applied
  `.goml` files that used a removed form, run the converter and `goodb migration lock`, and record the history again: from the last recorded migration back to the first converted
  one, `goodb migration mark <name> --forget` every one, then `--applied` each in the order of the files, with no `apply`
  in between ("Upgrading Syntax In Applied Migrations" in the migrations guide). `ORM240`, and the tool on a folder that
  it cannot read for a removed form, say so.
- **Diagnostics:** added `ORM655` (two items on one line without `;`) and `ORM656` (comma used as block item separator).

### Break — reference keys with `by (…)`, every part shared, and `@when_deleted(restrict)` (086, part 1)

- **Break (`by (…)` reference key syntax):** a reference now declares an alternate key or shared parts with `by (…)` —
  `room: Room by (tenant_id shared, code);`, `room: Room? by (tenant_id shared with org_id, code);`, or
  `room: Room by (code);` — targeting either the entity's primary key or any unconditional `unique` (no `where:`), in
  any order. Parentheses are required after `by`, `?` stands before `by`, and `by`/`shared`/`with` remain free as
  member names. The previous `Student(tenant_id: tenant_id)` syntax and `foreign key` / `@foreign_key` are removed
  (`ORM105`). Existing schemas that only change syntax emit byte-for-byte identical PostgreSQL and SQLite SQL.
- **Every part shared (`ORM353` removed):** all parts of `by (…)` may be shared with owner members (including a table's
  primary key member, e.g. `parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete);`). An
  all-shared reference adds no column of its own (`ORM631` on `@column`), is written through the shared owner members,
  and allows optional shared members (requiring `?` on the relation; all-required shared members cannot be `?`,
  `ORM630`).
- **`@when_deleted(restrict)`:** adds `ON DELETE RESTRICT` alongside `delete` (`CASCADE`) and `null` (`SET NULL`) on
  both PostgreSQL and SQLite, including migrations (`create`, `apply`, `status`/`ORM598`, `baseline`, SQLite rebuilds).
  On an all-shared optional reference where every shared member is optional, `@when_deleted(null)` emits plain
  `ON DELETE SET NULL` on both databases; when mixed with required shared members, it emits
  `ON DELETE SET NULL ("col", …)` (PostgreSQL 15+, `ORM597` unless `<GoodbDatabase>PostgreSql</GoodbDatabase>`).
- **Converter & tooling:** `tooling/convert-annotations` rewrites `Target(a: b)` / `Target(a: b)?` to `by (…)` across
  `.goql`, `.goml`, C# strings, and Markdown idempotently. Both Tree-sitter grammars (`goodbql`, `goml`), Zed queries,
  TextMate grammars, completion, hover, and Go-to-Definition/Find-All-References support `by (…)` and `restrict`.
  The Zed extension pins them, as version 0.30.0.
  Rewriting applied `.goml` files changes their hashes (`ORM240`): as for the entity rules (085, below), run
  `goodb migration lock` and, on a kept database, from the last recorded migration back to the first converted
  one, `goodb migration mark <name> --forget` every one, then `--applied` each in the order of the files, with no `apply`
  in between.
- **Diagnostics:** added `ORM628` (malformed `by (…)`), `ORM629` (unusable target key part), `ORM630` (all-shared
  optionality mismatch), `ORM631` (`@column` on all-shared reference); removed `ORM353` and `ORM354`.
- **Limits of part 1.** Reading, joining, shapes, backlinks, naming a part (`b.room.code`) and writing a reference with
  one column of its own (`b.room = code`) work. These do not yet, each a build error:
  - assigning a reference with two or more columns of its own, `null` included (`ORM065`): nothing writes it in a
    mutation, so only an optional one can be left out of an `insert`; writing it by parts is `ORM001`;
  - a parameter that is that key (`ORM553`, or `ORM065`/`ORM342` with a composite primary key): take the value of the
    part, `code: String`;
  - comparing by value one that also shares a part, `b.room == code` (`ORM342`): compare the part,
    `b.room.code == code`;
  - comparing it with a reference that holds a different key (`ORM065` or `ORM342`): compare the parts;
  - a `with` binding that holds the primary key, assigned to or compared with it (`ORM065`): `returning x.part`, and
    compare `b.room.part` where a part is shared;
  - `by (…)` on a member of a `record` (`ORM413`): leave it out, or write the parts as value members.
- **C# changes again in 0.1.0-alpha.3:** `<Ref>Id` and `<Ref><Part>` (`StudentId: Guid`, `RoomCode: string`) become one
  member of a typed key (`Student: StudentKey`), so C# that uses them has to change. Columns and SQL do not change.

### Queries — an optional reference that shares a part of its key is compared through the index (#117)

- `where b.optional_room == room`, where `optional_room: Room? by (tenant_id shared, code)`, compares the bare column of
  the shared part, so an index over `(tenant_id, code)` serves it on both databases. It is the same in the `where` of an
  `update` and of a `delete`, and where the parts are compared one by one with `==` and joined by `&&` or by another
  `where`. The rows are the same as before. Under `!` or `||`, and where the first own part is not compared beside
  it, the shared part is still read as absent with the reference.

### Diagnostics — `ORM036` beside a query that reads the refused key

- An entity with `@primary` on a reference named `id`, read by a query through another reference, reports `ORM036`. It
  stopped the generator (`CS8785`).

### Language — a `scalar` over an alias of another module (049)

- A `scalar` may extend an alias of another module: `scalar Code extending platform.Text`, or `Text` alone when only one
  module has it. It may also extend an alias of its own module by its qualified name.
- The queries and mutations with a parameter of such a scalar are now generated, and a `session` value typed by it has
  the type of the scalar.
- Before, the entity was generated, but those queries and mutations were left out of the generated code without an error.
  A `session` value typed by the scalar was affected too.

### Language — read a typed optional value inside a `Json` (089)

- Read object fields inside a `Json` column with `member["key"]…["key"] as Type` (also through references and `let`)
  in queries and mutations (`where` and assigned values). Keys must be text literals and `as Type` is required (`ORM670`,
  `ORM672`).
- Supported types are `String`, `Bool`, `Byte`, `Short`, `Int`, `Long`, `Float`, `Double`, and `Decimal` (`ORM671`).
  The result is always optional (`Type?`) and returns `null` without failing when the column is `NULL`, a key is
  missing, any step is not a JSON object (including arrays: `["0"]` is an object key), the JSON value is `null`, the
  JSON type differs (no coercion), or a number does not fit the target type.
- PostgreSQL (nested `CASE` with `->` object lookup and exact type/range guards) and SQLite (`goodb_json_*` SQLite
  functions registered per connection) return identical results, including special/empty/numeric/duplicate keys,
  scientific notation, and exact `Decimal` digits.
- Refused on `JsonText` (`ORM673`), in checks, policies, indexes, `@default`, and migrations (`ORM674`), on non-keyed
  or non-`Json` receivers (`ORM675`), and on keyed writes (`e.payload["k"] = v`, `ORM676`).
- **Editors:** both Tree-sitter grammars (`goodbql`, `goml`), TextMate grammars, completion (offering `as` after `["k"]`
  and the 9 types after `as`), hover, and semantic tokens support `as Type`. The Zed extension pins them, as version
  0.29.0.

### Editors — completion offers no record and no time that the build refuses

- A record is no longer offered as the element of a `Bag`, or of an optional `Set` or `Map`, parameter.
- A `DateTime` parameter is no longer offered as the value of a `LocalDateTime` member, nor the reverse (`ORM048`).

### Tool — `adopt` compares the condition of a partial index (063)

- **Break:** `goodb migration apply` refuses (`ORM575`), before anything of the migration runs, an adopted partial index
  whose condition is another one than that of the migration. It recorded it, and `status` then warned. A condition that
  only means the same, such as the two sides of an `AND` exchanged, is another one; on SQLite also one with a parenthesis
  more or less inside.
- A condition that cannot be compared is a warning of `apply`, with the reason. The general warning, that conditions of
  adopted indexes are not compared, is no longer said by `apply` and `status`; `script` still says it.
- `goodb migration baseline` compares the conditions of partial indexes, and lists those that differ.
- On PostgreSQL, a condition written by a restored dump, such as `IN` over a `varchar` column, is the same as the declared
  one.

### Language — the hour 24 is refused by every SDK

- `"24:00"` and `"2026-12-31T24:00:00"` are refused (`ORM271`, `ORM272`, `ORM274`) also under the .NET 11 SDK, which read
  them as the midnight that follows. Write `"00:00"` of the next day.

### Break — an empty projection, and an entity named as a value type

- **Breaking**: `select { }` in a query with `from` is a syntax error (`ORM001`); it selected every column. Name the
  members or write `select u`.
- **Breaking**: an `entity` with the name of a value type, such as `Date` or `Json`, is `ORM323`: a member of that type
  is read as the value. Rename it, and keep the name of its table with `@table`.
- **Breaking**: `x in []` and `x not in []` are never missing. With an optional `x`, an assignment of one is taken (it
  was `ORM065`), a selected one is `bool` and no longer `bool?`, and a `??` after one is `ORM065`: remove it.

### Bounded `update` for queues (`order by … take … skip locked`, 088)

- **`update … [order by …] take <n|param> [skip locked] set { … } [returning …]`**: claims rows in one statement without a
  separate query or explicit transaction. Without `returning`, returns `ValueTask<int>`; with `returning`, returns
  `ValueTask<IReadOnlyList<T>>` (for `take 1` too, empty when none match, order not promised).
- **PostgreSQL & SQLite**: emits a materialized CTE joined on the full primary key (`FOR UPDATE OF <alias> [SKIP LOCKED]` on
  PostgreSQL), obeys RLS policies (`Select` + `Update`), and increments `@concurrency` members. `take` works on SQLite in one
  statement; `skip locked` throws `NotSupportedException` on SQLite and reports `ORM654` in a SQLite-only project.
- **Diagnostics**: `ORM650` (invalid/misplaced/repeated selection clause, `skip <n>`, missing `take`, or on `delete`),
  `ORM651` (`take` with `matched by`), `ORM652` (`take` with a collection table), `ORM653` (keyless entity), `ORM654`
  (`skip locked` on SQLite-only project).
- **Editors**: both Tree-sitter grammars (`goodbql`, `goml`), TextMate grammar, and completion support `order by`, `take`,
  and `skip locked` on `update`.
  The Zed extension pins them, as version 0.27.0.

### Break — entity rules in a `rules` block after members (085)

- **Break (`rules { … }` block):** before an `entity` or `external entity`, only `@table(…)` remains. All entity-level
  rules (`primary`, `unique`, `check`, `index`, `policy`, `postgres::index`, `postgres::policy`, `postgres::check`,
  `sqlite::check`) move into a single `rules { … }` block at the end of `entity`, `abstract entity`, `trait`,
  `external entity`, `create entity`, and `adopt entity`, written without `@` and terminated by `;`. `rules` stays
  contextual (`rules: String;` remains valid). Generated SQL stays byte-for-byte identical.
- **Break (one place for each rule):** a rule over a single own member belongs on that member rather than in `rules`
  (`ORM623`): `@primary`, `@unique` (now also supported directly on to-one references, including composite-key
  references), `@index`, `@postgres::index(using: …)`, and GoodbQL `@check(…)` / `@postgres::check(…)` /
  `@sqlite::check(…)`. Conversely, `where:` and `include:` belong only in `rules`, not on a member (`ORM624`). Multi-member
  rules, `desc`, `where:`, `include:`, `ref.part`, inherited members, `primary(ref)`, 0- or multi-member `check`,
  `check` naming a reference, SQL `check` (`language: "sql"`, allowed in either), and `policy`/`postgres::policy` live
  in `rules`.
- **Break (migrations `.goml`):** `create`, `adopt`, and `external entity` use `rules { … }` and place single-own-member
  rules on members; `alter entity` uses unprefixed rules (`add unique(…);`, `remove unique(…);`, `adopt index(…);`,
  `add postgres::policy(…);`; `@table` and `@schema` stay `@`-prefixed). Old `@`-prefixed entity rules in `.goql` and
  `.goml` fail with `ORM105`.
- **Migration tool & applied databases (`ORM240`):** run
  `dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …` to rewrite `.goql`,
  `.goml`, C# string literals, and Markdown code blocks idempotently, then run `goodb migration lock`. Rewriting
  already-applied `.goml` files changes their hashes; on a kept database that already recorded those migrations, record the
  history again (no tables or rows are touched): from the last recorded migration back to the first converted
  one, `goodb migration mark <name> --forget` every one, then `--applied` each in the order of the files, with no `apply`
  in between.
- **Diagnostics:** `ORM620` (member after `rules`), `ORM621` (duplicate `rules` block), `ORM622` (empty `rules` block),
  `ORM623` (single-own-member rule written in `rules`), `ORM624` (`where:` or `include:` written on a member), and
  `ORM105` (old `@`-prefixed entity rules before `entity`, inside `rules`, or in `.goml`).
- **Editors:** both Tree-sitter grammars (`goodbql`, `goml`), Zed queries (`highlights.scm`, `outline.scm`,
  `indents.scm` for folding `rules`), TextMate grammars, completion, hover, and document outline support `rules { … }`.
  The Zed extension pins them, as version 0.26.0.

### Break — every value of C# that a column would round is refused (#72)

- **Breaking**: a parameter in a branch of `? :` or on a side of `??` and `??=`, a session value (also of
  `@default(session::x)`) and the value of a `with` binding now throw `ArgumentException` where they have more decimals
  than the column holds, also when the database would not take them. PostgreSQL rounded them, and SQLite kept them with
  the extra digits. A refused binding
  forbids the commit of the session's transaction.

### Break — aggregates as functions (087)

- **Break (collection aggregate methods removed):** `.Count(…)`, `.Any(…)`, `.All(…)`, `.Sum(…)`, `.Average(…)`,
  `.Min(…)`, and `.Max(…)` over collections and queries, along with lambda expressions (`x => …`), are replaced by
  built-in aggregate functions (`count`, `any`, `all`, `sum`, `average`, `min`, `max`) that take a collection, a `let`
  collection, or a query directly without inner parentheses. Methods that ask one value (`StartsWith`, `Contains`,
  `ContainsKey`, `Length`, etc.) stay methods. Result types, empty-collection semantics, null handling, exact
  `Decimal`, overflow, nesting limits, `List` ordering, and generated SQL are unchanged.

  | Before | After |
  | --- | --- |
  | `c.orders.Count()`, `c.orders.Any()` | `count(c.orders)`, `any(c.orders)` |
  | `c.orders.Count(o => o.paid)`, `c.orders.Any(o => o.paid)` | `count(from o in c.orders where o.paid)`, `any(from o in c.orders where o.paid)` |
  | `c.orders.All(o => o.total >= minimum)` | `all(from o in c.orders select o.total >= minimum)` |
  | `c.orders.Sum(o => o.total)` (and `Average`, `Min`, `Max`) | `sum(from o in c.orders select o.total)` (and `average`, `min`, `max`) |
  | `(from o in Order where … select o).Count()` | `count(from o in Order where …)` |
  | `p.tags.Count()` | `count(p.tags)` |

- **Names & diagnostics:** the seven aggregate names remain free for members, aliases, parameters, `let` bindings,
  entities, and units; declaring a schema `function` with one of these names is `ORM614`. Removed PascalCase methods
  and lambdas report `ORM105` with the equivalent new expression using the query's own names. Invalid arguments
  (including `count(distinct …)` and redundant inner parentheses) are `ORM610`, incompatible value types `ORM611`,
  aggregates in disallowed places (`@check`, policies, `@index(where:)`, `@default`, mutations) `ORM612`, and
  unsupported aggregates over column-stored value collections `ORM613`.
- **Migration tool:** run
  `dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …` to rewrite removed
  aggregate method calls across `.goql`, `.goml`, Markdown, and `llms.txt` (renaming lambda parameters that would shadow an
  in-scope name, leaving unreadable files untouched, idempotent on re-run, and never touching C# files).
- **Editors:** both Tree-sitter grammars (`goodbql`, `goml`), TextMate grammar, completion (aggregate names and what
  goes inside their parentheses), hover, and semantic tokens (`function` + `defaultLibrary`) support the new aggregate
  functions and drop the removed lambda highlight rules. The Zed extension pins them, as version 0.28.0.

### Language — sizes of types, and `column_type` over every type (079)

- `String(n)` is `varchar(n)` and `Decimal(p, s)` is `numeric(p, s)`, in a member, a `scalar` and an `alias`. New
  diagnostics: `ORM568`, `ORM569`, `ORM570`.
- `@postgres::column_type` is taken by every GoodbQL type, held to a table of types that keep its values (`ORM393`);
  `force: true` takes another.
- **Breaking**: `@length(n)` is refused (`ORM118`); write `String(n)`, `@max_length(n)` or `@length(n, n)`.
  `tooling/convert-annotations` rewrites it to `@length(n, n)`. A recorded migration still replays it.
- **Breaking**: an `external entity` whose table has a smaller size than the declared one is refused (`ORM436`).
- A parameter, a member of a `record` or an item of a list, with more decimals than its column holds throws
  `ArgumentException` before it is sent. A literal that does not fit is `ORM570` at the build.
- **Breaking**: `create`, and an `alter` in a file, leave a change of the column type of a member of a `record` that may
  refuse values to a `declare`, as for a member of an entity. The file was written, and `apply` refused it.
- `DecimalPlaces.Within` of `Goodb.Abstractions.Mapping` is new.
- Grammars: a size after `String` and `Decimal`, and `force:`. The Zed extension pins them, as version 0.25.0.

### Break — explicit `stream query`, and an `insert` that counts (081)

- **Break (`query` with `from`):** a `query` with `from` now returns `ValueTask<IReadOnlyList<T>>` instead of
  `IAsyncEnumerable<T>`. It runs when called, reads all rows without boxing or copying the list (returning an empty
  list when none match), closes the reader before returning so the next command in a transaction can run immediately,
  and logs from the call to the last row. Prefix a query with `stream query` (at module level or inside a `group`) to
  keep `IAsyncEnumerable<T>`. `stream` before a rowless query or a `mutation` is `ORM584`; `stream` remains free as a
  name elsewhere. Raw SQL `ISession.QueryAsync` stays a stream; `ISession.QueryListAsync` and
  `IDbSession.QueryListAsync` back list queries.
- **Break (plain `insert` without `returning`):** every write command without `returning` now returns `ValueTask<int>`
  (rows written: `1` for plain `insert` and `else update`, `1` or `0` for `else discard` and `else update … if`) and
  emits no `RETURNING` clause, so PostgreSQL needs no `SELECT` privilege and applies no `SELECT` policy to a plain
  `insert`. Ask for a `@generated` key or entity explicitly with `returning u.id` or `returning u`. A `with` binding
  of an `insert` without `returning` keeps returning the primary key. Where a trigger of the database suppresses the row,
  the method gives `0` and no longer throws; an `insert` before the last command of a mutation, whose count nobody sees,
  still throws.
- **Migration tool:** run
  `dotnet run --file tooling/convert-annotations/convert-annotations.cs -- --explicit-streams <file or directory> …`
  to add `stream` before every `query` with `from` and `returning <alias>` on every terminal plain `insert` without one
  so existing C# compiles unchanged; running it twice changes nothing, and unreadable files are left untouched. Then
  remove `stream` or `returning` where lists and counts are preferred.
- **Editors:** both Tree-sitter grammars (`goodbql`, `goml`), TextMate grammar, completion, hover, and semantic tokens
  support `stream query` and the updated signatures. The Zed extension pins them, as version 0.24.0.

### Migrations — `status` compares the `where` condition of a partial index (063)

- `goodb migration status` now warns (leaving `State: UpToDate` and exit code `0` without `--strict`) when a
  structurally matching partial index in the catalog has a different `where` condition than the migrations declare.
  PostgreSQL compares `pg_get_expr` of the existing index against that of the declared one built over a temporary copy
  of the table inside a rolled-back transaction (leaving nothing in the database, and warning that it was not compared
  when the role cannot create a temporary table); SQLite compares the `WHERE` tokens from `sqlite_schema`.

### Foreign keys — `@when_deleted(delete | null)` on references (084)

- **`@when_deleted(delete)`** emits `ON DELETE CASCADE` and **`@when_deleted(null)`** emits `ON DELETE SET NULL` on to-one
  references (including in `abstract entity`, `trait`, and referencing an `external entity`). Without `@when_deleted`,
  foreign keys stay `NO ACTION` with byte-identical SQL.
- **Shared columns**: `@when_deleted(delete)` works on both databases; `@when_deleted(null)` on a reference sharing owner
  columns (`Lead(tenant_id: tenant_id)?`) emits `ON DELETE SET NULL ("lead_id")` (PostgreSQL 15+) and requires
  `<GoodbDatabase>PostgreSql</GoodbDatabase>` (`ORM597`).
- **Migrations & catalog review**: `create`, replay, `apply`, `script`, and `baseline` support `@when_deleted`. Changing
  a delete rule drops no data by itself (recreates the FK on PostgreSQL; rebuilds the table on SQLite with
  `PRAGMA foreign_keys = OFF`, losing no child rows; adding a new single-column reference with `@when_deleted` on SQLite
  runs in place and is scriptable). `status` reports declared delete-rule mismatches as `ORM598` (`Diverged`) together
  with the PostgreSQL `ALTER TABLE` statement or SQLite rebuild instructions to add or replace the foreign key, and reports
  undeclared database rules on adopted databases as a warning remark only (never a failure). Note: an existing project
  whose database was taken over by `baseline` and lacks a declared foreign key or a collection table's
  `ON DELETE CASCADE` may begin to report `Diverged` (`ORM598`) in `status` until that key is added or replaced.
- **Diagnostics**: `ORM595` (invalid `@when_deleted` argument or target), `ORM596` (`null` on required reference or primary
  key own column), `ORM597` (`null` with shared parts without `<GoodbDatabase>PostgreSql</GoodbDatabase>`), `ORM598`
  (database foreign key delete rule differs from schema).
- **Editors**: both tree-sitter grammars (`goodbql`, `goml`), TextMate grammars, completion (`delete`, `null`), and hover
  support `@when_deleted`. The Zed extension pins them, as version 0.23.0.

### Language — records referring to types in other files and modules (049, 055)

- A `record` member now resolves entities, scalars and aliases across all files of its module and across modules
  (`module.Name` when needed, `ORM043` when ambiguous), matching entity references since feature 049. File order does
  not matter, and mutual references between files work.
- Generated C# keeps bare `<Entity>Key` in the same namespace and emits `global::<Namespace>.<Entity>Key` across
  namespaces; single-file output is unchanged.
- Non-composite-key entities and other records in another file now report `ORM413` (and traits/abstract entities report
  `ORM324`/`ORM096`) instead of `ORM002`; unknown names stay `ORM002`.
- Completion, go-to-definition, find references, `ProjectCheck.Run` parity and `migration create` all follow the same
  resolution.

### Break — `matched by … else`, in place of `on conflict` (083)

- **Break:** `on conflict` is removed (`ORM105`, which shows the new form). Run `tooling/convert-annotations` over your
  `.goql`, `.goml`, and test files to rewrite existing clauses automatically (preserving comments and shortening repeated
  assignments with `same` where it means the same; generated SQL stays byte-for-byte identical):

  | Old | New |
  | --- | --- |
  | `insert E a { … } on conflict ignore` | `insert E a { … } else discard` |
  | `insert E a { … } on conflict (a.k) ignore` | `insert E a matched by a.k { … } else discard` |
  | `insert E a { … } on conflict (a.k) keep` | `insert E a matched by a.k { … } else keep` |
  | `insert E a { … } on conflict (a.k) where cond update { … }` | `insert E a matched by a.k where cond { … } else update { … }` |
  | `insert E a { … } on conflict (a.k) update { a.v = v }` | `insert E a matched by a.k { … } else update same` |

- **`else keep`** (engine of 080, now announced): leaves the existing row untouched and returns it in the same round trip
  (requires `returning` or a `with` binding, `ORM581`; in lists, optional target or partial index is `ORM582`).
- **`same` and `except`**: `else update same [except a.m, …] [{ … }]` copies the `insert` assignments except primary key,
  `matched by`, and `overwrite` members; block assignments override copied ones (`ORM591` for invalid `except`).
- **Conditional `else update`**: `if condition` updates only when the condition holds (reading the stored row, `ORM594`;
  no subquery/aggregate/other entity, `ORM093`), leaving value, `@concurrency`, and `UPDATE` triggers untouched otherwise
  and returning by the trailing `else keep` or `else discard` (default `discard`). Comparisons with `NULL` do not hold;
  duplicate keys in a list fail cleanly on both PostgreSQL and SQLite even when `if` refuses items.
- **`update … matched by … else insert`**: an update that may meet no row (`update E a matched by a.k == v { … } else insert [same [except …]] [{ … }]`),
  compiled to one atomic `INSERT … ON CONFLICT DO UPDATE` statement in one round trip. `else insert same` copies `=`
  assignments (`ORM593` for `+=`/`-=`/`??=` or stored-row reads unless overridden or excepted).
- The converter writes `same` only where the entity is declared in the same file with its own key. Elsewhere it cannot see
  the primary key, which `same` leaves out, and keeps the assignments as they were written. Nor does it write
  `same except …`: a member that the insert gets later would be updated too, which the list of the update does not do.
- In an ordinary string of C#, the converter leaves the words `on conflict` alone where they are no piece of a clause (no
  `insert` before them, and neither a target nor a closing `ignore` after), and no longer ends with 1 for them.
- `else keep` from a list whose key has a part that is one value for all items, such as the tenant, takes time that grows
  with the list also where the statistics of PostgreSQL do not know that value yet. It read every row of the tenant once
  for each item.
- `update … matched by` refuses a key value that may be missing (`ORM590`): a missing value meets no row, so each call
  would insert one more.
- New diagnostics: `ORM590` (missing/invalid `matched by` or `else`), `ORM591` (`except` of a member not copied),
  `ORM592` (primary key assigned in `else update`), `ORM593` (stored-row change copied into `else insert`), `ORM594`
  (`if` not reading stored row, or misplaced `if`/`else`).
- Editors: both tree-sitter grammars (`goodbql`, `goml`), TextMate grammars, completion, hover, and semantic tokens
  support `matched by … else` and `update … matched by … else insert`. The Zed extension pins them, as version 0.22.0.
  The words `matched`, `same`, `except`, `keep`, and `discard` stay usable as names of members, parameters, and aliases.

### Language — warning for a mutation that may stay half written (070)

- **`ORM585` (warning):** the build and `goodb-language-server` now warn when a mutation has more than one write command,
  they are not all in one `atomic` block, and they cannot be sent in one round trip on PostgreSQL (such as a `@generated`
  or `@default(f())` key bound by `with`, a binding that may return no row, a table-backed collection, or commands split
  across a block boundary). In a project that references the SQLite provider alone, every mutation with more than one write
  command not all in one `atomic` block warns, because nothing is sent together there. One command never warns, even when
  Goodb makes several statements of it, nor does a mutation with `atomic(mode: "checkpoint")` (which already refuses
  running outside a transaction).
- **Break:** a project with warnings as errors stops at `ORM585`. Wrap the commands in `atomic { … }` (which costs nothing
  inside a transaction of the session), or silence it on purpose with `<NoWarn>$(NoWarn);ORM585</NoWarn>` (or keep it a
  warning with `<WarningsNotAsErrors>ORM585</WarningsNotAsErrors>`).

### Policies — holding the owner of the table too (`force: true`, 082)

- `@postgres::policy(…, force: true)` emits `ALTER TABLE … FORCE ROW LEVEL SECURITY` so a non-superuser table owner
  without `BYPASSRLS` is also held by the policy and accepted by Goodb's session. Belongs to `@postgres::policy` without
  `to:` (`ORM583` on `@policy`, with `to:`, or with any value other than `true`), inherited from `abstract entity` /
  `trait` and by collection tables; a child cannot take it off. Without `force: true`, output is unchanged.
- Migrations: `create` writes gaining `force: true` as an active `alter` and losing it as a comment requiring
  `--allow-destructive`; neither recreates the policy. `status`, `apply` and `baseline` check `relforcerowsecurity`
  (`ORM554` when lacking; undeclared `FORCE` is left untouched with a remark). Any PostgreSQL migration with a data
  statement, column fill, added column with `@default(f())`, SQL check (`language: "sql"`), or `sql` block runs with
  `SET LOCAL row_security = off` (or `SET row_security = off` without
  a transaction) in both `apply` and `script` — whether or not `force: true` is declared, while pure DDL migrations
  keep their text — so `sql` blocks, undeclared `FORCE` tables, migrators that are neither the table owner nor
  `BYPASSRLS` (over any policed table, with or without `force: true`), and old `sql` blocks that do `SET ROLE` and write
  fail loudly (`42501`) instead of silently filtering. The way out is to migrate as the table owner or as a role with
  `BYPASSRLS`; `SET [LOCAL] row_security = on` inside a `postgres::sql` block lasts until the end of that block, and
  Goodb restores `row_security = off` before the next change in both `apply` and `script` (with or without a
  transaction). Goodb's own fills,
  foreign-key additions and data statements over declared forced tables conditionally lift and restore `FORCE` inside
  the transaction only where `pg_class.relforcerowsecurity` is true and the role does not bypass RLS, preserving the
  prior state and letting non-owner `BYPASSRLS` roles migrate with grants.
- Completion offers `force:` and `true`, and the tree-sitter grammars accept boolean literals as named annotation
  arguments. The Zed extension pins them, as version 0.21.0.

### Language server — what stands between the parentheses of an index (039, 063)

- Over an entity, `@index(`, `@unique(` and `@primary(` are offered the members first, and `where:`, `name:` and the
  others after one. On a member they are offered the names alone. What was offered before did not build (`ORM036`).

### Fixed — `order by row` compared each row with every item on PostgreSQL (080)

- The time of an `insert` from a list with `returning … order by row` grew with the square of the list. The rows meet the
  items by a hash join now. Recompile: the SQL is in the generated code.

### Language — ordered list inserts (080)

- `returning … order by row` after `insert E s from row in list { … }` guarantees the returned rows follow the order of
  the input list on PostgreSQL (one statement with `WITH ORDINALITY`, or ordered by a `@generated` identity column without
  calling `nextval`) and SQLite (one row at a time inside a transaction or savepoint). Without `order by row`, the order
  stays unpromised and generated code is unchanged. New diagnostics: `ORM578` (only the bare item alias), `ORM579` (`order by`
  without `from … in` and `returning`), `ORM580` (entity without a primary key), and `ORM582` (optional target member or
  partial unique index on a list with `update` and `order by row`).
- Editors: tree-sitter and TextMate grammars support `order by` on mutations. The Zed extension pins them, as version
  0.20.0. Completion offers `order by`, `by`, and the item alias.

### Language server — references, highlights and symbols (039)

- `goodb-language-server` answers `textDocument/references`, `textDocument/documentHighlight` (read and write told
  apart) and `textDocument/documentSymbol` in `.goql` files. In Zed, the outline uses the last with
  `"document_symbols": "on"`. The grammars are unchanged.
- A `session::x` now goes to its declaration and shows it on hover. The hover of a `module`, `scalar` or `alias` without
  its `;` no longer shows the annotations of the next declaration, and that of a member of an entity declared twice no
  longer shows a column that is not made.

### Language — `??=`, and `??` in checks and policies (078)

- `a.x ??= value` in `set`, `on conflict ... update` and the data statements of migrations is `a.x = a.x ?? value`, with
  the same SQL. No new diagnostic.
- `??` is written in `@check`, in the `where:` of an index and in policies (`ORM132` for a `Decimal` or a `Float` in the
  first two, except on PostgreSQL alone). Nothing changes in a schema that builds today.
- Completion and the tree-sitter and TextMate grammars know `??=`, and the migration grammar knows `adopt @index`. The Zed
  extension pins them, as version 0.19.0.

### Tool — indexes that a database lacks or has as another one (063)

- **Break:** `goodb migration status` answers `Diverged`, and exits with 1, for an index of the applied migrations that is
  not in the database, or is there under its name as another one, such as a common index where a partial unique one is
  declared. It said `UpToDate`. New diagnostic: `ORM574`, with the statement that makes the index.
- `apply` and `baseline` warn of the same. The text of a condition is not compared.

### Migrations — `adopt @index(…)` (063)

- In `alter entity`, `adopt @index(…)`, `adopt @postgres::index(…)` and `adopt @unique(…, where: …)` take over an index
  that the database has: `apply` looks for it before anything of the migration runs, runs no SQL and records. New
  diagnostic: `ORM575`. The error of an index that is there says it. A migration that adopts an index makes, drops,
  renames or moves neither its table nor its columns.

### Break — a `with` is no longer all or nothing by itself (070)

- **Break:** Goodb opens no transaction that nobody asked for. A mutation with a `with` sends no `BEGIN` and sets no
  savepoint, so without a transaction of yours, what one command wrote may stay when a later one fails. **Put the
  commands that have to be all saved or none in a block:**

  ```goql
  mutation place_order(id: Uuid, item: Uuid) {
    atomic {
      with o = (insert Order x { x.id = id })
      insert Item i { i.id = item i.order = o }
    }
  }
  ```

  Nothing fails to build without it, so look for every `with` of your mutations. One command is all or nothing by itself, also
  one that changes a collection with `table:` (048), of which Goodb makes several statements.
- **Break:** in a transaction of the session, a mutation that throws after a statement of it ran forbids the commit, also when
  no statement failed: an `insert` that a trigger turned into nothing, a binding without its row, a key of another owner.
  Such a transaction could be committed when the command was sent by itself.
- `atomic(mode: "checkpoint") { … }` needs a transaction of the caller and undoes the block alone, leaving the transaction
  able to commit. New diagnostics: `ORM540` (mode), `ORM541` (a block in a block), `ORM542` (a block in a query),
  `ORM543` (a block that does not end in a command).
- A mutation may run several commands, `with` or not: the last gives the result.
- `ISession.ExecuteBatchAsync` begins nothing. `ISession.BeginCheckpointAsync`, `ISession.RequireTransactionForCheckpoint`,
  `ISession.ForbidCommit`, `IDbSession.SetCheckpointAsync` and `IDbCheckpoint` are new: **an implementation of `ISession` or
  `IDbSession` of yours has to add them**, and **rebuild** what was generated by an older build.
- Editors: the grammars read blocks and several commands, and require the alias of `insert`, `update` and `delete`, as
  the build does. The Zed extension pins them, as version 0.18.0. The language server offers `atomic`, `mode:` and its
  values, and describes a block on hover.

### Migrations — `create` ends the declaration of a function that moved (072)

- A function that moved to another module, the same one in the database, left `status` in drift, and each `create` wrote a
  file of comments until somebody wrote `drop function` by hand. `create` now writes it where nothing calls the former
  declaration. The migration that takes the last member off it, leaving only a kept column or a kept entity to call it,
  asks once with `todo;`; where only what is kept called it already, nothing is written until nothing does.

### Migrations — a policy stays while nothing of it changes (041)

- A migration dropped and created again every policy of a table that changed at all, such as a default that started to
  name its function in another module. A policy is now dropped only when PostgreSQL changes the type of a column that it
  reads, or when the policy itself changes. A rename of a column that a policy reads writes the comment of the policy
  again, and creates the policy if the database does not have it. A policy of that name whose comment is not the one
  Goodb gave it is left as it is, and `status` says it. A table that changes name or schema has the comment written again
  too, so that `status` names the script of that migration.
- A database that `baseline` or `mark` took over without a policy no longer gets it from an unrelated change of the
  table: `status` says it (`ORM554`), with the script to run. It still gets it, since it is the protection that the
  schema declares, from a migration that moves the table to another name or schema, renames a column that the policy
  reads, changes its type, or adds or removes a policy of the table.

### Language — one part of a reference in a key (040)

- `reference.part` in `@unique`, `@primary`, the target of `on conflict` and `.goml` is the column that the reference holds
  for that part. `ORM345` warns where a key brings a shared column that it does not name. Completion offers the names.
  The grammars are unchanged.
- **Break**: a project that takes warnings as errors stops at `ORM345`. Name the columns that the key is to have
  (`@unique(tenant_id, enrollment.id)`), or keep it a warning with `<WarningsNotAsErrors>ORM345</WarningsNotAsErrors>`.
- **Break**: a column that a key names twice, by a member and by the part of a reference that shares it, is `ORM036`, and
  a `@default` on a member that the primary key names as such a part is `ORM156`.
- `@index` and `@unique(…, where:)` take no part of a reference: `ORM508`. A part that is a composite reference has the
  columns of its own, and one that it shares is named too: `@unique(grade.tenant_id, grade.enrollment)`.
- **Break**, for a history that keeps a reference which shares a column: `keep` takes away a `@unique` over a column that
  the reference shares, or over one of its parts. It was replayed as one over the other columns of the reference. A
  later `remove @unique(enrollment)` of that history is refused: write `remove constraint "…"`, which takes away the
  constraint if it is there. A database that applied the `keep` before may still have it, for `sql` to drop.

### Build — a `@default(session::x)` with no `session x` and an `insert` that leaves the member out (041)

- The generator threw, and the build said only `CS8785` and generated nothing. It now says `ORM356` at the default.

### Build — arithmetic with a session value in a `@policy` (041)

- `+ - * / %` and a sign over `session::x` in a policy stopped the generator (`CS8785`, no place). They are written now.

### Migrations — a function with no name for the database stops `apply` before the first migration (066)

- A pending `insert` that needs a function with no name for the database (`ORM243`) was refused only when its
  migration was reached, after the earlier ones had run. Now `apply` refuses first and applies nothing.

### Migrations — no `session::x` in a data statement (031)

- A `session::x` written in an `insert`, `update` or `delete` of a migration was taken, and `apply` threw
  `NotSupportedException`. It is now `ORM239` at the value, in the build, `script` and `goodb-language-server`: write
  the value itself.

### Language — several results without `from` (056)

- A query without `from` may select parenthesized queries (collections or aggregates), declared functions, parameters, `let`
  values before `select`, and expressions over them in one statement, one round trip, and one snapshot: `select { items = (…),
  total = (…).Count(), has_open = (…).Any() }` or `select (…).Count()`.
- Returns `ValueTask<{Unit}Result>` (or `ValueTask<T>` for a single value) instead of `IAsyncEnumerable`. Supports `into`
  (root and nested), `let` before `select`, optional filters (`when` inside its parenthesized queries), `group`, `session::`
  and `@postgres::policy`.
- `ORM375` now refuses only row clauses, `distinct`, empty `select { }`, and trailing tokens in a query without `from`.
- **Breaking**: a query without `from` that selects calls of functions (042) returns `ValueTask<T>`, and was an
  `IAsyncEnumerable<T>`. Write `var number = await session.NextNumber("orders");` for what was read with `SingleAsync()` or
  `await foreach`. A function that gives several rows, or none, against its declaration is now an `InvalidOperationException`.

### Language — records as parameters, and an insert from a list (055)

- `record Name [extending Trait] { … }` is the word for what 048 called `struct`, which was never released and is now
  `ORM440`. It belongs to its module over all its files, and may hold the composite key of an entity.
- A mutation takes `Record` and `List<Record>` parameters. `insert E a from row in list { … }` writes one row for each item,
  in one statement, with `returning` as `ValueTask<IReadOnlyList<T>>`. New diagnostics: `ORM440` to `ORM445`.
- **Breaking**: an insert from a list with `returning` returns `ValueTask<IReadOnlyList<T>>` instead of
  `IAsyncEnumerable<T>`, writing once when awaited. Write `var rows = await session.AddShiftsReturning(…);` for what was
  read with `await foreach` or `.ToListAsync()`.
- In a `with`, a list that is only counted goes in the round trip of the insert of its parent.
- **Breaking**: a key of another owner that comes from a member of a `record`, or of an item of a list, throws
  `SharedPartMismatchException` before anything is sent, as one of a parameter does, so the transaction can still be
  committed. It therefore throws also where an `update` would reach no row, or an upsert would find no conflict.
- A null item of a list says its position in the `ArgumentNullException`, which names the parameter.
- `SharedPartMismatchException` for an item of a list sets `Position` (zero-based) and names the position and list
  parameter in its message.

### Language server — values that a member takes (055)

- A member that has to have a value is no longer offered a parameter that may be missing, nor a session value before `is null`.
- No entity is offered as the element of a collection with `table:`, which holds none.

### Build — a long chain of arithmetic (055)

- A chain of some 500 `+` could overflow the stack of the compiler, which ended without a diagnostic. It takes a third less
  of it.

### PostgreSQL provider — a list of instants is typed (055)

- A `List` of optional `DateTime` whose first item held nothing was typed by Npgsql as `timestamp`, and failed. The
  provider names `timestamptz[]`.

### Grammar — records and inserts from a list (055)

- Tree-sitter: `record … extending`, and `from row in list` after the alias of an `insert`. TextMate highlights the same
  words. The Zed extension pins them, as version 0.17.0.

### Language — collections with a table of their own (048)

- `titles: Map<Locale, String>(table: "product_titles")`, and the same for a `Set` and a `List`, keeps the items in a table
  of their own: written with the spellings of a collection of values, read in shapes, searched with `Any`, `All`, `Count`,
  `Contains` and `ContainsKey`. `record Address { … }` says the members of an item of a `List` or a `Map`.
- Migrations create, alter and drop the table; turning a column into a table is `ORM418` and written by hand. New
  diagnostics: `ORM410` to `ORM416`, `ORM418`, `ORM548` (two generated names that are one) and `ORM552`.
- The table of a collection of an entity with a policy (041) has a policy of its own, which holds its rows to those of the
  owners that the session sees. An entity with a policy for one command (`for:`, 069) takes no such collection (`ORM552`).
- A command that changes such a table runs in a transaction. On PostgreSQL the statements over the items of all its owners
  are one round trip.
- An element or a key of such a table takes no scalar with `@csharp` (`ORM396`) or `column_type` (`ORM393`), which the
  members of a `record` do, and `map[key]` does not read it (`ORM405`).

### Language server — completion of a key (048, 047)

- `scores[…]` is no longer offered a parameter, a function or a session value of a type that the map cannot have as a key.

### Grammar — collections with a table (048)

- Tree-sitter: `record`, and names in quotes in the parentheses of a collection, in schemas and migrations. TextMate
  highlights the same words. The Zed extension pins them, as version 0.15.0.

### Build — a project that runs on PostgreSQL alone (077)

- `<GoodbDatabase>PostgreSql</GoodbDatabase>` lifts the refusals that exist for SQLite: two tables of one name in two
  modules, one index name in two modules, two tables whose names differ in case alone, `Decimal` arithmetic and text `+`
  in a `@check`, a policy or the `where:` of an index, and the warning `ORM066`. Another value is `ORM564`.
- The generated code then has no SQL of SQLite. A SQLite session, `EnsureCreated` on SQLite and `goodb migration`
  over SQLite refuse the schema. Without the property nothing changes.
- `goodb migration script` reads the project of the current folder when the provider is SQLite.
- `ORM133` says that no `insert` can write a row of an entity without a column.

### Runtime — the PostgreSQL provider on Npgsql 10

- A statement that failed with a text like the marker of a role policy, over a table with such a policy, was told as the
  refusal of the role (`InvalidOperationException`) on Npgsql 10. It is told as the `PostgresException` that it is.

### Runtime — what an application holds and what a provider holds (053, 065)

- **A provider of your own no longer compiles.** `IDbSession.QueryAsync` and `ExecuteAsync` take an `AdmittedStatement`
  (`Goodb.Abstractions.Providers`): the statement that the build produced is its `Prepared`, and beside it are
  `TablesLeftToRole` and `DependsOnSessionValues`, which are no longer members of `PreparedStatement`, as is
  `LeavingToRole`. `TableLeftToRole` moved to the same namespace.
- A provider is given each statement of a batch as a `Goodb.Abstractions.Providers.BatchedStatement`. `AddRow` and
  `AddCount` return a `BatchedRow<T>` and a `BatchedCount` that only give the result (`Value`, `RowsAffected`), and
  `StatementBatch.Statements` is no longer public, so an `ISession` of your own can pass a batch on, but not read its
  statements or fill its results. Generated code is unchanged; **rebuild** what an older build produced.
- A batch built by hand is sent once. It could be sent again when its first row was not read, after the database had
  written it. One that the session refused before sending, as a lock outside a transaction, may still run.
- `AddRow` and `AddCount` throw `InvalidOperationException` once a call took the batch to be sent. A statement added
  while the call waited for its transaction was run without being admitted.
- `new AdmittedStatement(statement)` throws `ArgumentException` for a statement over a table with a policy: who calls
  `IDbSession` itself passes what is left to the role, `[]` where nothing is.
- `IEntityBinding.PolicyRoles` is gone: `IEntityBinding.PolicedTable` gives the table, whose `RolePolicies` name the
  roles. **Rebuild** what was generated by an older build: until then it says that a table has no policy, and
  `EnsureCreatedAsync` does not look for the roles (`ORM523`).
- `PreparedStatement.BindingWith` is no longer public.
- A package that reads internals of another asks for exactly its version: update the Goodb packages together.

### Build — generated types as `internal` (060)

- `<GoodbAccessibility>internal</GoodbAccessibility>` declares every generated type `internal`; `public` is the default.
  Another value is `ORM495`, in the build and in `goodb-language-server`.

### Language — a policy of a role for one command (069)

- `@postgres::policy(condition, to: "role", for: "delete")`: `for:` takes `"select"`, `"insert"`, `"update"` or `"delete"`,
  and needs `to:`. New diagnostic: `ORM535`. Migrations name it in `add` and `remove`.
- A session without values is let through for a role only when, for every command that the statement runs, a policy of
  the role reads no session value; the refusal names the command.
- `PolicyCommands`, `TableCommands`, `PreparedStatement.PolicedCommands`, `RolePolicy.Commands` and
  `TableLeftToRole.Command` are new. **Breaking**: `PolicedTable.RolesWithoutValues` is a method that takes the command.
- **Breaking**: `ORM522` is also told of a `name:` that repeats the name that Goodb derives for another policy of a role
  (065). The build passed, and the second `CREATE POLICY` failed in the database.

### Language server — completion of `for:` (069)

- `for:` is offered after `to:` in a policy, and its four values after it. The grammars are unchanged.

### Language — a `@range` that no row can hold (`ORM118`)

- `@range(5, 1)` was taken without a word. A least over the most, by value (numbers, dates and times; equal is right), is now
  an error, in a member, a `scalar` that a member uses, and a migration. Fix the schema. A migration that declares one no
  longer replays: edit the file and run `goodb migration lock`. A database that applied it refuses the edited file
  (`ORM240`): change its constraint there, and record the history again: from the last recorded migration back to the first
  edited one, `goodb migration mark <name> --forget` every one, then `--applied` each in the order of the files, with no
  `apply` in between.
- `@length(5, 3)` was `ORM118` already, with the syntax alone. Both now say which bound is over which.

### Language — a carriage return in a text (`ORM530`)

- A text in a `.goql` or `.goml` file that has a `CRLF` line end written in it is a warning: Git may change it. Add
  `*.goql text eol=lf` and `*.goml text eol=lf` to `.gitattributes`. A project that treats warnings as errors and has
  `CRLF` checkouts has to do it.
- `migration create` no longer proposes a change when the line ends of the schema and of the migrations differ. It reads
  `CRLF` as `LF`, and writes `LF` in the texts of a migration.

### Language — `null` in a branch of `? :` (052)

- `a.locked_until = keep ? until : null` is accepted where the conditional is the value assigned (`insert`, `set`,
  `overwrite`, `on conflict ... update`, nested conditionals), for a member that may be missing. It was `ORM001`. Elsewhere it
  still is, with a message that says where it can be. Tree-sitter and TextMate read it. The Zed extension pins it, as
  version 0.14.0.

### Language — a default that calls a function of another module (072)

- A `@default(f())` calls the function of the module where it is written. A `trait` or an `abstract entity` of another
  module needs no second `function` in the module that extends it. `@default(platform.f())` names one of another module.
- **Break**, only where both modules declare the name with different SQL: the default of the entity that extends now calls
  the function of the module of the trait, and not its own. Write `@default(app.f())` in an entity of `app` for its own, or
  rename one of the two.
- Where both modules declare it with the same SQL, as 066 asked for, the next `migration create` writes one migration that
  names the module (`alter id: Uuid @default(platform.f());`). The `DEFAULT` of the column is the same text; the second
  `function` may then go from the schema.
- An `insert` of a migration that leaves out a member whose default is a function calls it, as that of a mutation does
  (031). Where the function has no name for the database, `apply` and `script` refuse the migration and say to assign the
  member. A member left out whose default is `session::x` is `ORM239`; it was an exception of `apply`.
- Migration files that exist replay as they did. A migration names the module of a function when it is not that of the
  entity (`@default(platform.f())`), and `create` writes it so.
- Completion offers the functions of other modules in `@default(`, and the traits and abstract entities of other files after
  `extending` and `extending platform.`.

### Language — a list of entities as a parameter

- `List<Visit>`, where `Visit` is an entity, is `ORM555`, which says what a list takes; it was `ORM001`, an unknown type.

### Language server — what a `@default` takes (066, 072)

- The language server offers in `@default(…)` only the functions, the values of the session and the clock that fit the type
  of the member.

### Tool — `status --strict` (031)

- `goodb migration status --strict` exits with `1` when `status` gives any warning or error, such as another permissive
  policy on a table with a policy on PostgreSQL, a stale hash in `migrations.lock`, an `sql` block that is left out or a
  `todo` that is left. It prints what
  `status` prints, and one line more on standard error that says why it failed. Without `--strict` nothing changes.

### Runtime — session values over your own connection (067)

- `GoodbPostgres.CreateSession` and `GoodbSqlite.CreateSession` take session values, one record or a list, with a transaction.
  On PostgreSQL Goodb writes no setting: before each statement over a table with a policy, or of a unit that reads
  `session::x`, it compares each setting of your transaction with the value given, at one round trip, and refuses a missing
  or different one. On SQLite units bind the values. `ConfiguredSession.Over(open, dialect, options, values)`, in
  place of the one that took a session, `PreparedStatement.UnitReadsSessionValues` and `AdmittedStatement.DependsOnSessionValues` are new.
- **Rebuild** what was generated by an older build: only the new one marks the units that read `session::x`.
- A session over a connection without values now says in its refusal how to give them.

### Tool — the policy of an adopted table (049, 041)

- **Break:** `goodb migration status` answers `Diverged`, and exits with 1, for a table that the policy of its entity does not
  hold on PostgreSQL. It said `UpToDate`. New diagnostic: `ORM554`.
- `migration create` writes the policy of an entity that stops being `external` in an `alter entity` after the `adopt`, which
  makes it. It wrote it in the `adopt`, which makes nothing. A file that is applied stays as it is.
- `migration script` gives the statements of a policy that an `adopt` only says, in comments. It gave none.
- `migration apply` warns of a policy that is missing. `apply`, `status` and `baseline` name the other permissive policies of
  a table with a policy, which PostgreSQL joins with `OR`.

### Tool — suggestions of `migration create` across modules (031)

- The `rename entity` that `create` suggests for an entity of another module names the module, restores one that was kept,
  and writes the `@table` that the new name needs. Every suggestion can be put in the place of its `todo;` as it is.

### Language — an entity as the type of a parameter (049)

- **Break:** a parameter typed by a name that two modules declare is `ORM043`, and one typed by an entity whose key has one
  member is `ORM553`, which names the type of the key. Both were `ORM001`.

### Language server — a request over a text that changed (039)

- A request that waits while its document is edited is always answered with `ContentModified`. It could be answered from the
  text of before.

### Language — indexes, and `on conflict ignore` without a target (063)

- `@index(members…, where:, name:)` on entities, abstract entities, traits and members; `@unique(…, where:)` is a partial
  unique index; `@postgres::index` takes `using:` and `include:`. New diagnostics: `ORM508` to `ORM512`, `ORM514`
  and `ORM551` (an index on an `external entity`, which takes a partial `@unique` alone).
- `where:` of an index may be SQL, with `language: "sql"` and a `name:`, by the rules of a check in SQL. SQLite does not
  build a table again while such SQL names a column that was renamed or dropped (`ORM249`).
- A `remove` and then an `add` of a check or an index in SQL makes it anew, even when its text is the same, so that it
  binds to the column that currently holds the name.
- A function called in a `@check` is refused with `ORM132`; `std::now()` there said `ORM001`.
- `on conflict` may name the members of a partial unique index. `on conflict ignore` needs no target; `update` without one
  is `ORM513`.
- `.goml` has `add @index(…)` and `remove @index(name: …)`, and `create @index(…) entity`, or `@index` after a member there. `migration
  create` writes them, and `apply`, `script` and replay read them.
- `EnsureCreatedAsync` creates the indexes, and those that are missing on a table that exists. On PostgreSQL an index that is
  there locks nothing and asks for no owner.
- A column that several members of an `@index`, a `@unique(…, where:)` or an `include:` bring is taken once, at its first
  place, where it was `ORM508`. A member that brings no column of its own is still refused.

### Grammar — indexes (063)

- Tree-sitter and TextMate highlight `asc`, `desc`, `where:` and `include:` in an annotation, and the `where` of a conflict
  target. The Zed extension pins them, as version 0.16.0.

### Grammar — a list of roles (065)

- Tree-sitter reads `to: ("a", "b")`. The Zed extension pins it, as version 0.11.0.

### Language — a policy for a role (065)

- `@postgres::policy(condition, to: "role")`, or `to: ("a", "b")`, beside the policy without `to:`. Its condition may read
  no session value, as `true`. New diagnostics: `ORM520` to `ORM523`.
- A role whose `to:` policy reads no session value may use the table without values. `migration apply` and
  `EnsureCreatedAsync` refuse a database without the role. `PolicedTable.RolePolicies`, `RolePolicy`,
  `TableLeftToRole`, `AdmittedStatement.TablesLeftToRole` and `IEntityBinding.PolicedTable` are new.

### Language server — completion (039)

- `goodb-language-server` answers `textDocument/completion` in `.goql` files: keywords, types, entities and their members,
  shapes, annotations, options of collections, functions, methods and values of the session. The grammars are unchanged.

### Language — two bounds of a length, and a default from the database (066)

- `@length(min, max, name: "…")` is one constraint of both bounds; `@length(n)` is as it was.
- `@default(f())` calls a declared `function`, also on the only member of a key. New diagnostics: `ORM525`, `ORM526`.
- The migration language has `create function`, `alter function` and `drop function`.

### Grammar — functions in migrations (066)

- The grammars of `.goml` read and highlight the three statements; calls inside an annotation are highlighted as calls.
  The Zed extension pins them, as version 0.12.0.

### Language — a name that is no type

- `ORM001`, `ORM002`, `ORM003`, `ORM033` and `ORM370` list the value types for a name that is none of them. `ORM065` says
  that `Contains` and `ContainsKey` of a collection of values take a value and no lambda.

### Language — `select u.member`

- `select u.email` and `select distinct u.email` in a query say to write `select { u.email }`, in place of the message of
  the removed leading-dot form.

### Language — a value outside `@one_of`

- A unit that assigns a written value that `@one_of` does not list, or compares a member with one (`==`, `!=`, `in`), is
  `ORM425`, with the listed values. **A build that passed can fail now.** What a comparison falls back to, by `??` or
  `? :`, may be any value, and an `external entity` is left out. A value that an old row holds is passed as a parameter.

### Language — the key of a reference joins nothing

- Reading members of the key of a to-one reference (`where i.buffet.id == x`, `order by`, `select`, shapes, `let`,
  aggregates, `update`/`delete`) reads the columns of the row, without a join or an `EXISTS`. **What can change:** a row
  whose target a policy hides, or that points at no row in a database without the foreign key, is no longer left out by
  such a read.

### Runtime — the statements of a `with` block in one round trip (053)

- The statements of a mutation with a `with` block that need no value from the database between them go in one
  `NpgsqlBatch` on PostgreSQL, without `BEGIN` and `COMMIT` when that is all of them. SQLite runs them as before.
- `IDbSession.ExecuteBatchAsync` and `CommitsBatchAsOne`, `ISession.ExecuteBatchAsync` and `StatementBatch` are new.
  A provider of your own implements both members of the port; `StatementsInTurn` runs the statements one by one for it.
- Outside a transaction, PostgreSQL commits a batch before its rows are read: an `insert` that a trigger turns into
  nothing, or a converter that throws on a returned row, no longer undoes the other statements.
- Every statement of a batch is held as it is alone before the first one runs: by its policies, by the question of the role
  (065), and by the values that the application applies (067), which are compared once for the whole batch.

### Language server — completion (039)

- `tags.Contains(…)` and `scores.ContainsKey(…)` of a collection of values are no longer offered a parameter, a function or a
  session value of a type that the collection cannot hold.
- After `module.`, an alias of that module is offered also in a file whose own module has none.

### Language — column types of a function (062)

- The parameters and the result of a `function` take `@postgres::column_type("…")`: a column of that type is passed as it
  is, and everything else is cast to it. `migration status --check` asks for the function with these types.

### Grammar — column types of a function (062)

- Tree-sitter and TextMate read the annotation there. The Zed extension pins them, as version 0.10.0.

### Language — the tenant in a key (062)

- A member of a key of several members takes `@default(session::x)`, so an `insert` leaves the tenant to the session.
  `ORM156` stays for a literal or `std::now()` on a key, and for any default on a key of one member.

### Language — row locks in a query (059)

- `for update`, `for no key update`, `for share` and `for key share`, with `of`, `skip locked` and `nowait`, after `take` and
  before `select`. PostgreSQL only. New diagnostics: `ORM490` to `ORM494`.
- The method of such a query throws `InvalidOperationException` outside a transaction and `NotSupportedException` on SQLite.
  `PreparedStatement.LocksRows` is new.

### Grammar — row locks (059)

- Tree-sitter and TextMate highlight the clause. The Zed extension pins them, as version 0.8.0.

### Runtime — a session over your own connection (051)

- `GoodbPostgres.CreateSession` and `GoodbSqlite.CreateSession` take an open connection and its transaction, which stay the
  caller's. There, `BeginTransactionAsync` throws, and a unit, as a mutation with a `with` block, is a savepoint.
- The log has `SavepointSet`, `SavepointReleased` and `SavepointRolledBack` (1017 to 1019).
- A unit that cannot be rolled back, as one left while a reader of the application runs on PostgreSQL, saves nothing:
  Goodb closes the connection and the transaction is lost with it.
- A row lock (059) may be taken in the transaction that was given with the connection.
- Fixed, for every session: on PostgreSQL, an enumeration that was paused when its transaction ended read, and then ended,
  the rows of the statement that ran after it. It now throws `InvalidOperationException`.
- It holds no session values: a table with a policy, and a unit that reads `session::x`, are refused there.

### Language — a `check` written in SQL (061)

- `@check("…", language: "sql", name: "…")` writes the condition in SQL; without `language:` it is GoodbQL, in quotes or
  not, with errors at their place inside the text.
- `@postgres::check` and `@sqlite::check` hold in one database. `migration create`, `apply`, `script` and `baseline`
  follow, and `ConstraintSnapshot.Database` says the database. New diagnostics: `ORM500` to `ORM504`.
- Migrations: `remove @postgres::check(name: "…")`.

### Language — session values and policies (041)

- `session tenant_id: Uuid;` declares a value that a session holds, read as `session::tenant_id` in `@default`, policies and
  units, and given with `OpenSessionAsync(new SchoolSessionValues { TenantId = … })`.
- `@postgres::policy(condition)` in front of an `entity`, an `abstract entity` or a `trait` is a row level security policy;
  `@policy(condition)` has to hold on every database, so SQLite refuses it. New diagnostics: `ORM355` to `ORM361`.
- Migrations have `create`, `alter` and `drop session`, and `add` and `remove @policy(…)`; removing one needs
  `--allow-destructive`.
- `ORM360` and `ORM361` compare columns: a tenant that is a reference (`shop: Shop`, in the policy, in the key or shared by
  another reference) no longer gives a warning that has no answer.
- Several modules may read one setting of the database, when their session values have one type.

### Grammar — session values (041)

- Tree-sitter: `session` declarations in schemas and migrations, and `session::name`. TextMate highlights the same words. The
  Zed extension pins it, as version 0.5.0.

### Language — one item of a map, and values read from an entity (047)

- `map[key]` reads one item of a `Map`, in queries and in the expressions of a mutation. It is optional; the item of a map of
  entities is read by a join, and is written `p.titles[locale]?.text`, `let` or a shape. A `List` has no `[…]` (`ORM405`).
- `emails: Set<String>(from: Contact, value: address)` is a collection of the values that the rows of an entity hold: it only
  reads, has no column and writes no migration. New diagnostics: `ORM405` to `ORM409`.

### Grammar — one item of a map (047)

- Tree-sitter: `map[key]`, and `from:` and `value:` in the parentheses of a collection. TextMate highlights the same words.
  The Zed extension pins it, as version 0.6.0.

### Runtime — logging the SQL (050)

- `PostgreSqlOptions` and `SqliteOptions` take an `ILoggerFactory`: every statement, and begin, commit and rollback, are logged in the category
  `Goodb.Sql`, and so is a connection that does not open, with stable event ids (`SqlLogEvents`). Values of parameters are written only with `LogParameterValues`.
- Every `CreateSessionFactory` and `CreateDataSource` takes the options of its provider. The function that configured each
  SQLite connection is now `SqliteOptions.ConfigureConnection`. `Goodb.Core` now depends on
  `Microsoft.Extensions.Logging.Abstractions`.
- `IDataSource`, `IDbSession`, `ISession` and `ISessionFactory` have no member with a default: whoever wraps them implements every one.

### Tool — a migration written by hand (031)

- `goodb migration lock` adds the lines of files that come after all those of the lock. It asked to run itself.

### Language — C# types of your own (045)

- `scalar X extending Base @csharp("Type", converter: "Converter")`: the generated code has the type of the user where it had
  that of the base, through `Goodb.Abstractions.Mapping.IDatabaseConverter<TValue, TDatabase>`. The database does not change.
  New errors: `ORM395` to `ORM398`.
- The generated result records are `partial`, as the entities are.
- A scalar without `@csharp` is a parameter type too, of the C# type of its base. **Breaking:** a scalar with the name of a
  type of the language, or of an entity of its module, is `ORM323`; rename it.
- A reference to an entity with a key of one member is compared, by `==` and `!=`, with a parameter or a `with` binding of
  the key: `b.owner == owner`.

### Language — `Bytes` (054)

- `Bytes` is a value type: `byte[]` in C#, `bytea` on PostgreSQL, `BLOB` on SQLite. `==`, `!=`, `in` with a list parameter,
  `Length` (bytes), `@unique`, `@max_length`, `@min_length` and `@length`.
- A schema that already uses the name has to change: an `alias Bytes` is `ORM323`, and a member of type `Bytes` is now the
  value type even where the module has an `entity Bytes`. A `scalar Bytes` has to be renamed.
- A part that a reference shares (`Target(part: member)`) is no `Json`, `JsonText` or `Bytes` (`ORM351`).

### Language — the shape of an item inside a collection (047)

- `(from p in Page … select { scan = p.scans[code] { code } })` gives a record of the shape. It gave the whole entity, so the
  type of that member changes where this is written.

### Grammar — `Bytes` (054)

- Tree-sitter and TextMate highlight `Bytes` as a type. The Zed extension pins them, as version 0.7.0.

### Language — writing a missing value (052)

- `name: Type?` declares a parameter whose value may be missing; the C# parameter is nullable and has no default.
- `null` is a value where one is assigned: `insert`, `set`, `overwrite`, `on conflict … update` and data statements.
- A required member that is given either is `ORM065`. A `Type?` parameter is refused where it would be compared.
- `UtcInstant.From(DateTime?)` is new in `Goodb.Abstractions`, which generated code uses for a `DateTime?` that is
  validated or is a part of a key.

### Grammar — missing values (052)

- Tree-sitter: `?` after the type of a parameter, and `null_literal` in an assignment. TextMate highlights `null` as a
  constant. The Zed extension pins them, as version 0.9.0.

### Language — references across files and modules, and external entities (049)

- A name is looked for in its module, over all its files, and then in the whole project: a reference, a collection,
  `extending`, a scalar or an alias no longer has to be in the file that uses it. `module.Name` says which one.
- **Breaking**: a function of another module is `module.name(…)`; `module::name(…)` is `ORM105`, which writes the new form.
- `external entity` maps a table of another project. Migrations declare it (`external entity`, `adopt entity`), and `apply`,
  `status` and `baseline` check it in the database.
- An `external entity` takes no `@postgres::policy`, and its columns are compared by the column type they name (044).
- New errors: `ORM430`–`ORM436`.

### Grammar — references across files and modules (049)

- Tree-sitter: qualified names of types and entities, `external entity` in schemas and migrations, and `adopt entity` in
  migrations. TextMate highlights the same words. The Zed extension pins them, as version 0.13.0.

### Providers and tool — encrypted connections, your own data source, .NET 11

- A connection to PostgreSQL from a connection string is encrypted when the server offers it, as Npgsql documents `SSL Mode`.
  It was in clear text without saying so, and `SSL Mode=Require` failed.
- `GoodbPostgres.CreateSessionFactory` and `CreateDataSource` take an `NpgsqlDataSource` that the application configured, and
  leave it to the application to dispose.
- The `goodb` tool runs on the newest .NET of the machine and takes projects for .NET 11.
- A commit asked after the connection had fallen throws `LostTransactionException`: it was not sent, and nothing was kept.

### Language — extensions of PostgreSQL (043)

- A schema declares `postgres::extension name @schema("s");`, and migrations have `create`, `alter`, `keep`, `restore` and
  `drop postgres::extension`. New errors: `ORM385` to `ORM387`, and the refusals `ORM252` to `ORM254`.
- `migration status` says which declared functions the database does not have, and `--check` fails for them. `apply` has
  `--project`, `--no-build`, `--configuration` and `--framework`, for the same warning.

### Grammar — extensions of PostgreSQL (043)

- Tree-sitter: `extension_definition` and `extension_name` in schemas; `create_extension`, `alter_extension` and the
  disposals in migrations. TextMate highlights the same words.

### Language — `into` for objects with children (046)

- The root of a shape, each nested object (to-one and to-many) and each query in parentheses may name the type that it
  builds: `customer: { id, name } into Domain.Customer`. A `Set` of such a type compares its elements by the properties named
  as the members of the key.
- `ORM059` no longer refuses `into` after a shape. New errors: `ORM400` (`into` after one member of a collection) and `ORM401`
  (`into` in a query in parentheses whose rows are no member of the result).
- A member called `into` that follows a nested shape now needs a comma before it.

### Grammar — `into` on the nodes of a shape (046)

- Tree-sitter: `shape_field` of a nested shape takes an `into_clause`. TextMate highlights it. The Zed extension pins it.

### Language — a key of another owner is an error (040, breaking)

- A key written to a reference that shares members (`student: Student(tenant_id: tenant_id)`) has to have the values that
  the row holds for them. One that differs throws `SharedPartMismatchException` and writes no row. It was ignored, and
  the row could point at another row of its own owner with the same rest of the key.
- The provider packages and `Goodb.Abstractions` have to be of the same version as the generator.

### Language — the type of a column in one database (044)

- `@postgres::column_type("…")` on a member or a `scalar` gives the column another PostgreSQL type, such as a `Uuid` in
  `varchar(36)` or a `String` in `citext`. The C# type does not change; the SQL casts.
- Migrations record it and change it. A change that may refuse or lose values is written with `declare` (`ORM255`).
- It holds for a tenant that a policy and a session value keep apart (041), and for the items of a map (047).
- New errors: `ORM390` to `ORM394`. SQL of a schema without the annotation does not change.
- The grammars read it already, as any `@database::name`.

### Language — annotations after the type, and `.goml` (038, breaking)

- A member, a `scalar` and a `module` take their annotations after their type or name: `id: Uuid @primary;`,
  `scalar Code extending String @max_length(3);`, `module sales @schema("public");`. In front they are `ORM105`, which shows
  the new text. `entity`, `abstract entity` and `trait` keep them in front.
- The files of migrations end in `.goml` and their language is the Goodb Migration Language. One that still ends in `.goqm`
  is `ORM234`, with its new name.
- `tooling/convert-annotations` rewrites both languages, also in C# strings and in Markdown.

### Grammar — annotations after the type, and `goml-tree-sitter` (038, breaking)

- The grammar of migrations is `tooling/grammar/goml-tree-sitter`, and its scope `source.goml`.

### Tooling — the VS Code extension is gone, for now

- `tooling/vscode-goodbql` is removed: Zed comes first. The TextMate grammars stay, with their tests, for editors that read
  them.

### Language — `index:` keeps the position of a list (034)

- `List<T>(index: member, start: n)` orders the list by that member and then by the key, instead of `order:` (`ORM310`).
- An `insert` of the element that leaves the member out writes the highest position of its owner plus 1, or `start` (0) for
  the first, computed by the statement. Nothing else maintains the positions.
- New errors: `ORM310` to `ORM314`.

### Grammar — `index:` and `start:` (034)

- Tree-sitter: an option of a collection may be a whole number (`option_number`). TextMate and VS Code highlight it.

### Grammar — colors of the TextMate grammars

- The TextMate grammars, of schemas and of migrations, give entities, fields, parameters, locals of `let`, annotations and
  methods their own scopes, listed in `docs/editor-integration.md`. Words of the language used as names stay names.
- A text that spans lines is highlighted as one, and the body of a PostgreSQL `sql` block no longer ends inside a text
  that an `E'…'` goes on with on a further line.
- The Zed query of migrations highlights `in`, `is`, `not` and `null` as keywords, as that of schemas does.
- `tooling/grammar/examples/` shows most of the language.

### Language — collections are configured in parentheses, and a `Set` is a set (034, breaking)

- `@order_by(a, b desc)` and `@key(member)` are `ORM105`: write `List<T>(order: [a, b desc])` and
  `Map<K, V>(key: member)`. `tooling/convert-annotations` rewrites them.
- `owner: member` says which reference of the element a collection belongs to, where there are several.
- A `Set<T>` in a result is an `IReadOnlySet<T>` that compares by key. A shape of it has to select the key (`ORM303`); declare
  the collection a `Bag<T>` to read it as a list.
- A shape may take one member of the elements: `titles: text`.

### Grammar — the options of a collection (034)

- Tree-sitter: `collection_options` after the type of a member, and a `shape_field` of one member. The `desc` of an annotation
  argument is gone. TextMate, VS Code and the Zed queries highlight them.

### Language — `List` has an order and `Map` a key (030, breaking)

034 replaces the annotations named here with options of the collection.

- `List<T>` takes `@order_by(member, …)`, `desc` after a member, and comes back in that order, ended by the key of the
  element. A `List` without it is a build error (`ORM175`): add `@order_by`, or write `Set<T>`, which is what it did.
- `Map<K, V>` takes `@key(member)`, unique in its owner, and is an `IReadOnlyDictionary<K, …>` in a result instead of an
  `IReadOnlyList<…>`. A `Map` without `@key` is a build error (`ORM177`). The `@unique` it needs is a migration.
- `Bag<T>` behaves as `Set<T>`.

### Grammar — `@order_by` (030)

- Tree-sitter: an `argument` may be a `member` followed by `desc`. TextMate, VS Code and the Zed queries highlight it.

### Language — values that the schema fills (029)

- `@generated` on a `Short`, `Int` or `Long` member that alone is the primary key: the database fills it at the insert.
- `@default(value)` and `@default(std::now())`: an insert that leaves the member out writes the value, and the column has
  it as its `DEFAULT`. A changed default is a migration that destroys nothing.
- `overwrite a.x = …`, in an `insert`, writes a `@generated` or `@concurrency` member in place of what fills it.
- The XML documentation of a mutation names what is filled for it.

### Language — `@concurrency` is counted by Goodb (breaking)

- An insert writes 0 and every update adds 1. A command that assigns the member is a build error (`ORM158`). What to
  write now: delete the assignment (`a.version = 0` in an insert, `a.version = a.version + 1` in an update) and the
  parameter that only fed it. An import that carries versions writes `overwrite a.version = x.version`. The condition on
  the version stays in `where`, written by you.
- `@concurrency` stands on a number that is not optional and is no part of the key. On a `String` or a `Char` it is
  `ORM030`; on an optional member or a key, `ORM157`. Removing the annotation from such a member keeps the column, and
  the next migration drops the `DEFAULT 0` that Goodb gave it.
- An upsert can now update an entity that has a version (`ORM094` is gone): the update half adds 1 to the version of the
  row that exists.

### Grammar — values that the schema fills (029)

- Tree-sitter: an `assignment` has an optional `modifier` field (`overwrite`), and `std::now()` is a `builtin_call`, in
  annotations too. TextMate, VS Code and the Zed queries highlight both.

### Schema — unary `+` in a `check`

- The `+` is no longer part of the definition: SQLite compared `+column` without the type of the column, so a `Decimal`
  check took and refused the wrong rows. A schema that has one gets a migration that replaces that constraint, which needs
  `--allow-destructive`.

### Language — `returning` on `update` and `delete` (breaking)

- The generated method returns a nullable result, and `null` means that no row matched; it used to throw. `returning` of one
  optional member is now a build error (`ORM150`): write `returning { x.member }`. A stale `concurrency` version therefore
  gives `null`, not an exception.

### Grammar — upsert (023)

- `on conflict (…) update { … }` and `on conflict (…) ignore` after an `insert` are read and highlighted.

### Grammar — predicate expressions (016)

- Tree-sitter, TextMate and the Zed queries read parameters by name, `from x in Source`, `when`, `skip`, `take`, `ascending`,
  `descending`, `!`, `is null`, `in`, `not in` and list literals.

### Grammar — annotations (breaking)

- Constraints and database names are annotations in front of what they describe: `@primary`, `@unique(a, b)`,
  `@check(…)`, `@table("t", schema: "s")`, `@column("c")`, `@schema("s")`. A member and a scalar end in `;`.
- Tree-sitter: new `annotation` node; `constraint_statement`, `annotation_statement`, `member_block`,
  `database_name`, `on_clause` and `as_clause` are gone. Highlight queries (also the Zed copy), TextMate (also
  the VS Code copy) and a corpus under `goodbql-tree-sitter/test/corpus` follow.

### Grammar — unit groups

- `group name { … }` is highlighted: `group` as a keyword and the name after it. Elsewhere `group` stays an ordinary identifier.

### Grammar — verified end to end with the tree-sitter CLI

- The Tree-sitter grammar (`grammar.js`) now **generates cleanly** with `tree-sitter generate`
  (previously it had an unresolved `field_declaration` / `relationship_declaration` conflict and
  was never run through the CLI). Schema members are unified into a single `member_declaration`.
- Added support the real DSL needs: `#` line comments, member access (`a.writer.name`),
  binary-operator precedence, `order by … asc/desc`, root-object shapes (`select a { … }`),
  nested shapes (`writer: { … }`), comma- or whitespace-separated shape fields, and the `into`
  clause (009 US3).
- `highlights.scm` now distinguishes types/entity names (`@type`), declared members (`@property`),
  and parameters (`@variable.parameter`) from generic identifiers — and is validated against the
  grammar. The Zed copy is kept in sync.
- `validate-grammar.sh` now (when the tree-sitter CLI is present) generates the parser and parses
  the edge-case fixtures, the real repository samples (incl. the 009 conformance catalog), a
  synthesized large file, and compiles the highlight query. Wired into CI as the `grammar` job.
- Added `tree-sitter.json` metadata and committed the generated parser artifacts so consumers can
  build without the CLI.

## 2026-05 (Initial Release)

**First public delivery of GoodbQL editor support.**

### Highlights

- **VS Code**: Initial release of the GoodbQL extension providing syntax highlighting and basic language configuration for `.goql` files. Automatic activation, no manual setup required.
- **Zed**: Initial support via development extension using the shared Tree-sitter grammar.
- **Grammar**: Portable grammar strategy established (Tree-sitter as primary + TextMate as secondary) and published under `tooling/grammar/`.
- **Documentation**: Comprehensive [Editor Integration Guide](docs/editor-integration.md) with installation instructions and best-effort guidance for GitHub and other repository viewers.
- **Repository Support**: Clear `.gitattributes` workaround documented for reasonable highlighting on GitHub today.

### Scope of this release

This release focuses on **syntax highlighting only**. More advanced language features (diagnostics, completions, formatting, semantic tokens) are planned for future iterations.

### Artifacts

- VS Code extension package: `tooling/vscode-goodbql/goodbql-0.1.0.vsix`
- Shared grammar: `tooling/grammar/`
- Zed development extension: `tooling/zed-goodbql/`

### Next Steps (planned)

- Improve grammar coverage for newer GoodbQL constructs.
- Publish VS Code extension to the Marketplace.
- Contribute Tree-sitter grammar to GitHub Linguist for first-class web highlighting.
- Explore richer support in other editors (JetBrains Rider, etc.).

---

*This is the first delivery of dedicated tooling for the GoodbQL language.*