# Migrations

For who changes a `.goml` file, `migration create` or how a migration runs. What the commands do is in
[the guide](../docs/guides/migrations.md), and why it is so in [031](../specs/031-migration-language/spec.md).

## Replay and planner

- `create` never reads a database: it replays the files and compares them with the `.goql` texts that the build
  registered (`SchemaSnapshot.Sources`). It reads back what it wrote before it says that it is done.
- So a rule belongs to two places: the replay (`src/Goodb.Language/Replay`) and the planner
  (`src/Goodb.Migrations/Authoring/Planning`). Test it with a file written by hand and with what `create` writes.
- The replay drops a constraint whose names it does not find and says nothing. A new way to name a column in a key has
  to be proven on a real database.
- A schema of this repository that changes also changes its `tests/Goodb.Language.Tests/Replay/Schemas/<project>.goml`
  (`RepositorySchemaReplayTests`).
- Between two statements of a migration a reference may not fit its target, as when a shared part changes on both
  sides. It then keeps the columns that it had, and the foreign key that the database has stays, also through a
  `declare`. A column or a key made of what the reference falls back to there would lose data. A key of the columns that it
  falls back to is not made either, also where those have the same names (#193): a person who writes the second side
  knows only the keys of the schema.
  The other states are read under the names that the members have in this one (`NearbyState`, `MemberOrigins`), so that
  a rename between the two sides does not hide the reference.
- `remove index(name: …)` finds an index by its name, which is derived from its columns. One over a part that left the key
  of its target has no column to derive it from, so the replay holds its last columns (`IndexMember.HeldColumns`),
  after each change and not only where a file ends: one file may make the index and take the part away.
- A kept table has the columns that its references had (`KeptColumn.Held`), each with the name that its part has now: a
  rename of the part changes it there too (`KeptRecords.RenamePart`), as in the keys and the indexes that name it. Without
  that, the lowering finds no column for a key of the kept table and drops it from the database.
- In a `declare`, a change of a key may give other names to what is named after the columns of a reference to it, also
  between two statements, where a part leaves. `create` writes the removal of such an index before every block that
  changes a key, and of a `unique` that is removed by its name where a block before its own would change that name.
  `RemovalPlaces` decides it for both, by what the name is once the statements before it have run.
  An external entity is declared anew before every `declare`, so what follows its key is removed in a block before that.
- Declaring an external entity with another key runs nothing, but the next statement that runs makes the foreign keys to it
  anew, whatever that statement is about. Where the new columns come from a `declare`, `create` writes the external entity
  right before it, and nothing between the two (`ExternalKeyChanges`).
- `keep` and `drop`, of a reference or of its entity, read the columns from the key that the target has by then, and the
  table has those of the key before. So what leaves goes before the external entity (`EarlyDepartures`), and with it what
  refers to an entity that leaves, and each check or index in SQL of the table, which may read the column.
  What a policy of the schema before holds is a comment, which a person follows where it stands: it goes there too, after the one that removes the
  policy (#299).
- The rule of the three: a statement stands where the keys that it reads are those of the columns that the table has. What
  goes away reads the keys before, what comes reads the new ones, and the new key of an external entity stands between.
- What leaves and cannot go before the external entity needs a migration of its own (#287). `ClosedPlan` decides it by replays, and no rule foresees
  it: the plan that writes all stands where it replays and every kept reference has the columns of its table
  (`KeptReferences`). Else the plan for `SchemaBeforeKeys` is tried, the project without the new keys that `HeldExternalKeys` names
  and without what is new and refers to them. It is given only where it replays and the next plan has the key. Else the
  first one is, whose replay says what is in the way, or which is refused (`ORM236`) where it replays but would record
  columns that the table does not have.
- `KeptReferences` takes a type that only became wider for that of the table, as `alter` gives it to what refers to the key too. A
  statement that says what a table is (`external`, `adopt`) gives it in the replay alone. So the columns that change their type at such
  a statement are read from the tables around it (`UnfollowedColumns`), and not guessed from what is external: a key may have parts of
  both kinds, also through others, and SQLite has one type for an `Int` and a `Long` (#389).
- The same columns of a reference that **stays** are of the project (#299). `ClosedPlan` reads them off the replay of a first plan, and plans
  again with them (`UnfollowedMembers`): the `declare` restates the reference, and what refers to an entity whose key has one waits for
  it as for any new key. Those of an entity whose changes wait are a `todo` of their own.
- A reference in the primary key of its own entity goes with that key (`RemovalPlace.WithOwnKey`), after all that refers to the
  entity and before the key of its target.
- Two indexes, or two `unique`, that have the same columns are not the same declaration: a statement on a member acts on
  the names. Before `create` takes one for the other it asks what the old names are of in the project
  (`EntityShape.HasOneMeaningFor`), and of an index that is declared twice it asks it of each (`ComparedIndex.Repeats`).
- Forward only: there is no `down`. A migration that landed is in the lock file with its hash, and is not edited.

A member that becomes a relation (086) is an opening of its own: `ConversionOpenings` writes it, the replay says what it gives, and the
rest is planned over that. An opening that does not replay is not written, so that the planner needs no rule of it. In a
constraint or an index the name of a relation stands for every column, the shared ones included, so that the replay has to
write `relation.part` in the place of the member (`MemberConversion`), or the index grows a column without a word.
Two cases stay as they were before there were conversions, because a file that a database ran has to give what it gave:
a `declare` follows no rule and refuses nothing, and no rule follows a relation to an entity that comes later in the
file. A smaller size of what becomes a value again is held to the entity that it referred to, if that is there, and the type to the value
that it was (#363). Such a relation is judged once the parts of its `by (…)` are there, not once its entity is. A relation that
becomes a value is followed, but a file may still remove a rule by the name that it had, which `FormerRules` remembers
for that migration. The former names end with their migration, so that where one file makes a relation a value and a
relation again, a later file names the rule by `owner`, and no longer by `owner.id`.

## A new change

Each change of a schema is a `DatabaseChange`. A new one answers, and a wrong answer loses data:

- `Deletes`: whether data may go away, which then needs `--allow-destructive`.
- `TouchesRows`: whether it reads or writes rows. On PostgreSQL such a migration runs with `row_security = off`, and
  `ForceRowSecuritySql` lifts `FORCE` only where the table has it and the role does not pass by it
  ([082](../specs/082-forced-policies/spec.md)).
- `Schemas`: which schemas of the database it names. None may name the one of the history.

## Applying

- `mark --converted` holds the SQL of the history against that of the file (`ConvertedSqlProof`), which holds only while
  both are written by the same code: `apply` and the proof run each statement by `MigrationStatements`. A new statement
  whose run does what its text does not say has to tell the proof, as `ChangeSql.RemovedByName` does, or a changed file
  is taken for a converted one.
- What `--accept` writes into the record is what a run by this version would (`DifferingSql.Sql`): on SQLite the SQL of the run
  on the empty database, and not that of the file, or the next `mark --converted` would ask again. Nothing but the proof
  reads the SQL of the history.
- `apply` and `script` say the same steps in two ways. What is added to one is added to the other (`IScriptText`).
- SQLite cannot turn foreign keys off inside a transaction. `SqliteStatementExecution` turns them off before it, checks
  them before the commit and turns them on again. A rebuild (`SqliteRebuild`) drops the old table, which with foreign
  keys on deletes its rows first, and those of other tables with it where a rule cascades.
- What the server has to have for an extension is looked at for all the pending migrations before the first one runs, so
  that none stays half way ([043](../specs/043-extensions/spec.md)).

- PostgreSQL alters no table that has a check of a foreign key waiting for the commit (`55006`). `ForeignKeyCheckSwitches`
  puts `SET CONSTRAINTS ALL IMMEDIATE` before a change that comes after rows, and `DEFERRED` before the rows that follow,
  in a schema with `@checked_at(commit)` alone. A new kind of change that writes rows has to be one there
  ([097](../specs/097-checked-at/spec.md)).

## Comparing with the catalog

- `apply`, `status` and `baseline` say the same of a database that is not what the files say: `SchemaReview`, made of
  `PolicyReview`, `IndexReview`, `ForeignKeyReview` and `ConstraintReview`. A new thing to compare is a part of it, and
  not of one command. `IConstraintLookup` reads all constraints and foreign keys in one PostgreSQL query for every live
  table, and via `PRAGMA table_info`, `PRAGMA index_list`, `PRAGMA foreign_key_list`, and `SqliteTableDefinition` on
  SQLite.
- The same query reads the unique indexes of a table with a `unique`, and what holds its name (`PostgreSqlRelationRow`), as a constraint
  shares its name with its index. `UniqueOverIndex` suggests `USING INDEX` only for the index that the constraint would make
  itself. PostgreSQL takes more: one with `INCLUDE` or `NULLS NOT DISTINCT` becomes another constraint without a word, and the part
  of a partitioned index one that keeps that index from being dropped (#430). Whether an operator class is the default one is read
  off `pg_get_indexdef`, which writes only one that is not.
- `PolicyReview` asks the policies of the tables that have one in the schema. Of another it asks only whether it has any, and only where
  it has row level security, which the query of the columns brings. That query runs for every table, so it never reads `pg_policy`:
  a role that may not read that catalog would then fail where no table has row level security too (#465).
- Never compare the condition of the catalog with the text of the schema: PostgreSQL writes it back in words of its own.
  `PostgreSqlIndexCondition` has PostgreSQL write both. One that cannot be compared is a warning, and never a refusal.
  `PostgreSqlIndexKey` does the same for a call in the key, with its collation; there a difference is another index
  ([101](../specs/101-index-functions/spec.md)). Both work over the copy of `PostgreSqlTableProbe`.
- A `COALESCE` inside another is the one of its values before two texts are compared, of the catalog, of `sqlite_schema` or of the
  history: an older version wrote a chain of `??` so (#409). `CoalesceText` is that rule, and no comparison has one of its own.
  PostgreSQL reads what it gives again, over the copy of the table or as a temporary view.
- What a generated column computes is compared as the call in a key is, over the same copy (`PostgreSqlTableProbe`). On SQLite the text of
  the table says it, and that it is `STORED`: `table_info` hides such a column. A `VIRTUAL` one is taken for no kept member
  ([116](../specs/116-stored-members/spec.md)).
- PostgreSQL changes no type of a column that a generated one reads, drops none without `CASCADE`, and before 17 changes no expression.
  So the generated column goes first and comes back last, and its indexes with it. A migration says the one statement, and the
  translation of each database does the rest (116).
- The rule of a period (108) is looked for as an index and is told as a constraint: `PostgreSqlPeriodLookup` finds it, and
  `IndexReview.DifferingRules` has what differs (`ORM645`), a condition too. `TableElements` leaves it out, as a migration
  adds it after the check, by a statement of its own: together, PostgreSQL answers a wrong row with `22000`.
- An insert leaves its defaults to the table, so `IDefaultLookup` holds each `DEFAULT` of a database to that of the migrations (`ORM645`).
  On PostgreSQL it reads and compares defaults with `SET LOCAL search_path = pg_catalog, pg_temp` for that transaction, and computes only constants and the clock, as a default may be `nextval(…)`; a call is compared by what PostgreSQL writes of it over the copy of
  the table. External entity defaults are checked there too as warnings (not `Diverged`); `ORM436` refuses a missing one. A default that a migration would not write, or one that the insert writes itself, is out of `ColumnDef.IsLeftToTheTable`.
- A column of an index may take two places in the key of SQLite (`distinct_nulls: false`). Code that writes, pairs or compares the key
  of a database, for both databases or for SQLite, asks its renderer for `IndexKeyParts`, and never for the columns alone.
  What is of PostgreSQL alone asks for the columns, each of which is one place there.
- A foreign key is found by its columns and its target, and its name is what the next one gets. A name alone finds none:
  databases that were taken over have names that no schema says, and a schema may give a key the name of another one,
  which `DROP CONSTRAINT` would then take.
- No pragma of SQLite says that a foreign key is deferred: `SqliteForeignKeyCheckTimes` reads it from the text of the table.
- An `external entity` is never created, altered or dropped. Its table is only checked (`ExternalTableCheck`,
  [049](../specs/049-module-references/spec.md)). An `external view` is checked there too: it is an `EntityModel` with
  `IsExternalView`, among the entities of its module and not among its `Views`, which are those with a query (099).
- A view has no identity as an entity has. Who follows one over the statements keeps its `ViewName`, and asks it for the name
  that it has after a `rename module`.
- Tables and views have one space of names, so a view over the name of an entity with a table is a `todo`, and `keep` does not make
  room for it. `ViewSuccession` has the order (#308): an entity gives its name up after what refers to it, a view comes after
  those that it reads, and `adopt view` is resolved where it stands. An external view that lets go of a reference comes
  before what it referred to is taken away; where it cannot yet, an external entity leaves after all of them. The
  tables that leave with no view of their name are kept before all else, as nothing that refers to a table stops a `keep`. What a table under a view refers to stays (`KeepOrder`).
  Which views wait is said by `WaitingViews`, and all do while something is blocked. `FunctionLines` and
  `StayingCallerOf` ask it: what reads a name that a table still has, and every caller of a function that a waiting view
  holds. What reads an `external view` over a table reads the table until then; only where the replay refuses that does
  `ClosedPlan` plan again with those readers waiting.
- On SQLite every statement gives an `AlterSqliteTable` of each table, and most have no SQL. Ask `SqliteAlterationPlanner` before
  one is taken for a change.
- When what is external is asked for is decided in `ExternalDeclarations` alone, for entities and views, and for `apply`, `script`, `baseline` and
  `status`: each declaration right before its migration, where a pending one before that has SQL of a person, and else before
  all. The last one is asked for whole. One that another follows refuses only what the last would refuse too (`AskedExternal`): the files between
  them are over that table, so it is looked at, and a database may be past it, so what either says is held. What counts as another
  declaration is what the database would be asked, under the name that it has there (`NameInDatabase`). A script of some files knows
  the later ones, and asks for none of theirs. The name is that of then, as a pending
  `rename module` takes the schema with it; `status` alone asks for all of it at once, under the last name. A script asks again where a file
  declares one, as the block of its first file may be aborted. What is asked is one query for each database (`PostgreSqlExternalQuestion`,
  `SqliteExternalQuestion`), which `apply` runs and a script holds.
- What an external view reads is known to the catalog alone. `IViewLookup.UnheldReadsAsync` follows `pg_rewrite` and
  `pg_depend` for the warning of `status`, and nothing else asks for it.
- A file is read alone, and what the query of a view means may depend on the functions of the module: `distinct (…)` is a call
  where it has that function (#291). So the parser gives both readings (`DeclareView.QueryCallingDistinct`), and the replay
  takes one at the statement (`ViewStatements.ModelAt`): the call, or distinct values where only they say something, since files
  of before the call was read cannot be written again (#346). `ViewShape.Says` compares the calls beside the text, since the
  same text may say another thing. `lower(x)` is of the language where the module has no such function (105), so `ViewCalls` asks what it declares.
- `create` writes `std.` before a call of the language while the migrations still have a function of its name
  (`SchemaShape.Beside`): the replay would read the name alone as that function, and each `create` would write the same again.
- The modules of a replay have their functions as `ModuleFunctions` alone, which defaults and indexes read. Who resolves
  views gives them by `ModuleFunctions.DeclaredByModules`. A data statement calls none, so its judge gives them to the views
  alone.
- A materialized view has no row level security, so nothing that has some may be under it (099). The build knows the policies of the
  schema (`MaterializedViewRules`). What is external, or was turned on by hand, is asked of the catalog with `RowSecurityUnderView`: in front of the
  `CREATE` by the names that the query will read, and of a view that is there from its oid, as a name may be that of another table since.
- A materialized view is made at its place, as other views are, so what the same file writes after it is not in its rows:
  `ViewsInDatabase.CatchUp` reads it again at the end. A statement that fills a column writes too (`TouchesRows`).
- Row security may come under a materialized view by any statement of any file, or by hand between two. So `CatchUp` ends every
  migration with the question of `ORM699`, and looks for no cause: one `RefuseRowSecurity` for all the views that the schema had at
  any moment of it (`_keeping`, which only grows), before it reads any view again. Without a transaction it is no statement of the file but
  `PreparedMigration.LastQuestion`, asked before the record. `FirstQuestion` asks the same before anything runs, as nothing
  can be taken back. In a transaction the end is enough.
- PostgreSQL has the indexes of a view among the names of its schema, and no table of the model has them:
  `RelationNameRules.OfViews` compares them in a project, and `ReplayedSchemaRules.NamesTakenFrom` in a replay. Neither may run
  for who only completes a file, whose tables may not be ones yet.
- Two views of PostgreSQL whose texts differ are compared by `pg_rewrite.ev_action` (`PostgreSqlViewTree`), without the aliases and the
  places of the text. Take nothing else out of it: what is left there by mistake is a difference that a person sees, and what is taken
  out by mistake is another view that nobody is told of. A renamed column of the view keeps its old name there, so `pg_attribute` is asked too.
- `DROP VIEW` takes the grants, the owner and the comments. So what is said of a view that differs is made in `PostgreSqlViewCorrection`: the columns of the
  temporary view are held against those that are there, as `CREATE OR REPLACE VIEW` does, and where nobody compared them both ways are told.
  What a migration says inside a statement (`RowSecurityUnderView.LetItRun`) is recorded in the history, so its words do not change.
- `adopt` runs nothing and records what is there. An index and a view are looked for before their migration
  (`AdoptedIndexCheck`, `AdoptedViewCheck`), and
  `AdoptionRules` refuses to adopt one over other columns ([063](../specs/063-indexes/spec.md)).
