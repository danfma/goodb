# The Language And Its Parsers

For who changes what GoodbQL reads: syntax, names, annotations, types and their rules, in `src/Goodb.Language`. How the
front end reaches the generator, the tool and the language server is in [the architecture](../docs/contributing/architecture.md).

## Two compilations, one source

- `Goodb.SourceGeneration` compiles the files of `src/Goodb.Language` into itself. They have to build for
  `netstandard2.0` and `net10.0`, use no Roslyn, and stay in the `Goodb.SourceGeneration` namespaces.
- `src/Goodb.Abstractions/Mapping/TimeZoneShape.cs` is compiled into Language and the generator too, so its pattern has
  to hold on `netstandard2.0`.
- `ProjectCheck.Run` (the library, for the language server) and `GoodbGenerator` (the build) each put the rules
  together. A new pass over files is called from both, and `MigrationCheck.Run` with `MigrationChecks` are the pair for
  migrations. `ParityTests` compares the two.
- What passes between the steps of `GoodbGenerator` is compared by value, or every key pressed generates everything
  again: use `EquatableArray<T>` in a model, never a list or an array.
- A new build property goes in four places: `ProjectSettings`, `GoodbGenerator`, the `CompilerVisibleProperty` items of
  `src/Goodb.SourceGeneration/build/Goodb.SourceGeneration.targets`, and `ProjectBuild` of the language server, which
  reads project files without MSBuild.

## Reading files

- An `alias` serves its whole module, so names are read from all files before any file is parsed. Read files with
  `SchemaReader.ReadAll`; `SchemaReader.Read` knows the aliases of its own file alone
  ([035](../specs/035-alias-and-trait/spec.md)).
- One file cannot say what a name of another file is. `SchemaLinker` gives each reference the module of its target.
  Never look for an entity by its bare name after that: two modules may have the same one
  ([049](../specs/049-module-references/spec.md)).
- A schema or a migration file with any diagnostic is not read further (`SchemaModel.IsValid`, `MigrationFile.IsValid`),
  a warning included. A warning is a pass of its own over the text, as `LineEndWarnings` is.
- The text in quotes keeps the line ends of its file. What compares or hashes texts reads CRLF as LF
  (`LineEnds.AsLineFeeds`).

## Where an item ends

- `ItemEnd` owns it, in schemas and in migrations. `ItemEnd.After` says what stands after an item (a `;`, its end, a comma, the
  cursor, or something on the same line), and a parser acts on the answer: `TokenStream.EndsItem` for declarations, members, rules and
  changes, and the `End…` methods of `UnitParser` and `ReadEntityChanges` of `MigrationParser` for what has an answer of its own to
  the same line. No parser compares lines: it asks `ItemEnd` or `TokenStream.StartsNewLine`
  ([090](../specs/090-line-ends/spec.md)).
- A word that begins a declaration is a line of `DeclarationWords`, and one that begins a statement or a change of a migration a
  line of `MigrationWords`. Recovery from an error, the words after `module` and `scalar`, and the missing `;` go by them.
  `SchemaParser.Declarations` has what a completion offers for each, and a test holds its words to the table.
- **A new continuation**, which is what goes on with an item from the next line, is read by the parser of that item before it asks for
  the end: an operator in `ExpressionParser`, an annotation or `by (` in the reader of members, a clause in `UnitParser`. The grammars cannot
  do that, as their scanner decides at the new line: add it to `is_operator_continuation`, `starts_word_operator_continuation` or
  `starts_command_continuation`, or to the marks under `MEMBER_LINE_END`, in `tooling/grammar/goodbql-tree-sitter/src/scanner.c`
  and in the `scanner.c` of the other grammar too.
- Each form is a case of `tests/Goodb.Language.Tests/LineEnds/line-end-cases.json`: a text with another that means the same, or with the code
  that refuses it. The tests of the compiler and `tooling/grammar/validate-grammar.sh` read the one list. `"grammars": "take"`
  is for what the grammars read on purpose and the compiler refuses.
- After a clause of a query and after a command of a mutation more than one `;` is taken. Anywhere else the second is an error.

## Words and forms

- A new word is contextual: it is a word only where the grammar expects it, and stays free as the name of a member, a
  parameter or a unit. `ClauseWords` lists those that open a clause, and there a missing value would otherwise take the
  next word as its name.
- A parser tells the cursor what it takes (`AskedCursor.Expects`, an `Expectation`), and completion knows nothing else.
  A place that says nothing completes nothing.
- A parser that reads the value of an assignment notes where the text ended (`UnitParser.NoteCutShort`), or
  `UnfinishedConsequences` cannot hold back the errors that only follow from a unit that is still being written.
- A form that is refused in the middle of a value is passed over whole (`ExpressionParser.PassOverQuery`). What is left of
  it would be read as the next assignment, whose errors are no syntax errors, so `DropSyntaxErrorsAfter` keeps them.
- `b.session.title` is a value of the session of module `b` only where `b` is no name of the unit, and that is decided while it is read: what
  goes over a unit by its `NameExpression`s sees no other. A new place that reads an expression, or a new kind of name, says it in
  `ExpressionParser.IsNameAround` ([123](../specs/123-session-of-another-module/spec.md)).
- Every name that is read goes to `ParserNames`. Definition, hover, references and highlights are lookups in the
  `NameIndex` made of them, and a name that was not recorded is not found.
- A form that is taken away stays an error with its replacement (`ORM105`, `RemovedFormSuggestion`), and
  `tooling/convert-annotations/convert-annotations.cs` rewrites it. The converter also takes GoodbQL in C# strings and
  in Markdown.
- The converter reads tokens and has no parser. What it knows of types is `DeclaredSchema` and `ExpressionShapes`
  ([105](../specs/105-one-syntax/spec.md)), which say nothing where they do not know: a form whose meaning depends on a
  type is then left with a note. It keeps every name that a migration renamed or dropped, so a name that was two things
  is in doubt too.
- `a.x ??= v` is read as `a.x = a.x ?? v`. Only `Assignment.IsCoalescing` still knows, for the messages
  ([078](../specs/078-coalesce-assignment/spec.md)).
- `count`, `any`, `all`, `sum`, `average`, `min` and `max` are functions only where `(` follows, and free names elsewhere;
  a `function` of a schema may not take one (`ORM614`). `AggregateFunctions` is the one table of what each takes and
  gives, for the parser, the planner (`AggregatePlanner`), completion and hover. A query is their argument without
  parentheses of its own ([087](../specs/087-aggregates/spec.md)).
- **Dates: to read a part is a member, and to build or to compute is a function.** `d.year` is a member, since a wrong name is
  an error of the build, which a name in a text (`date_get(d, "year")`) is not. `datetime(day, time, zone)` is a function.
  Each new one comes with a real case ([109](../specs/109-datetime-of-a-place/spec.md)). The one exception is the days of a `Date`,
  which are `+` and `-` (`DateArithmetic`): it has nothing smaller, so the number needs no unit
  ([117](../specs/117-days-of-a-date/spec.md)). An instant takes `seconds(n)`, `minutes(n)` and `hours(n)`, which no type names: they stand
  beside `+` and `-` alone (`DurationArithmetic`), so that no value is left whose length depends on a place
  ([126](../specs/126-durations/spec.md)).
- `sum(c.orders.each.total)` becomes its query in the parser (`EachForm`), so nothing plans it a second time. The parser
  does not know the schema, where a member may be named `each`. Code that does calls
  `AggregateCallExpression.ReadBy`, which goes back to the path as it was written where that path is a collection itself.
- `null` is a value only where one is assigned, or as a branch of a `? :` (`PredicateTranslator.Branches`, `NullExpression`). The other
  branch types it, and where the choice is the value assigned (`PredicateTranslator.Assigned`) the member types both
  ([113](../specs/113-null-as-a-branch/spec.md)). `Type?` on a
  parameter is a value that may be missing ([052](../specs/052-missing-values/spec.md)), and `= value` is what it is when the
  caller leaves it out: they are not the same thing ([100](../specs/100-parameter-defaults/spec.md)). Only the signature
  reads the default. A clause asks `MayBeMissing`, and `OmissibleClause` whether its `when` has to name the parameter.
- What a condition shows of a parameter to be there (#423) is known by `ShownPresence` alone; of a column that is a key of an order,
  `PresentKeys` judges the SQL (#441). The scope keeps it while a part is read
  (`PredicateScope.Showing`), in `VisibleNames`, so that a `let` is read with what was shown where it was written, and who reads a
  parameter asks the scope. What goes over a condition without the translator, or takes its conjuncts one by one as `WriteFilter`
  does, asks `ShownPresence` itself. It is known in the SQL and not in C#, as a `when` is: the value is still bound as one that may be
  missing. `Absence.Shown` keeps a `??` after it from being refused.
- What the `where` of an `update` shows to its `set` and its `returning` (#472) is `FilterPresence`, which has members of the row too.
  `BeforeTheWrite` is for the `set`, and `AfterTheWrite` leaves out what the `set` writes, by column, as references share them. What is read
  there is `Absence.ShownByFilter`: who writes SQL asks `IsWrittenAsOptional`, so that a statement keeps its SQL.
- A `where`, `skip` or `take` in parentheses answers for its own parameters. The clause around it answers for the rest of
  the query (`SubqueryExpression.PartsWithoutWhen`): what it selects, joins and sorts by
  ([102](../specs/102-filters-left-out/spec.md)). The `or where` clauses are inside the `WhereClause` that they follow
  (`Alternatives`), so what reads the clauses of a query cannot take one for a filter of its own.

## The model

- `trait` and `abstract entity` are one declaration. Ask `EntityKinds` where they differ; do not compare the kind.
- What an entity says of itself (`primary`, `unique`, `check`, …) stands in `rules { … }`. `EntityRulePlacement` says for
  schemas and for migrations what goes there and what goes on a member. The place is part of the name: a check without
  `name:` is `{table}_check` in `rules` and `{table}_{column}_check` on a member. So a migration leaves one without a
  name in `rules`, and the converter writes the name that it had ([085](../specs/085-entity-rules/spec.md)).
- A message names a rule as the user has to write it (`EntityRulePlacement.Quoted`), and it is often made before the
  word `entity` is read: annotations in front of a declaration or in a change are read with `AnnotationReader.ReadInFront`,
  never with `Read`.
- An `external view` is among the `Entities` of a `SchemaModel`, and a `view` among its `Views`. Ask the list that says what it
  is for, and never join the two: `Tables` (what declares its columns), `ReadByName` (what a unit reads), `Referable` and
  `Reachable` (what a reference may lead to), `Declared` (what takes a name, templates too)
  ([099](../specs/099-views/spec.md)).
- `ProjectEntities.Gathered` has the entities, whose views have no members yet. `EntitiesWithViews` plans the query of each
  view over them and gives the whole: what judges units asks for that one.
- A collection with a table of its own is an `EntityModel` that no file declares. What goes over the tables of a schema
  has to add `CollectionTables.Of(entity)` ([collections](collections.md)).
- A target of a constraint or of an index may be `reference.part`, one dotted name (`PartName`). What filters or
  compares such names takes `PartName.MemberOf` first. `EntityColumns.KeyNames` gives the names as they are written, and
  `KeyMemberNames` the members ([040](../specs/040-composite-references/spec.md)).
  A `check` and the `where:` of an index read a part too: `EntityColumns.ConstraintMembers` has one member for each, with
  what guards a shared one, and `NamedParts` of a constraint or of an index gives those that it names, in its condition too.
  `IndexModel.NamedMembers` are members too, and `WrittenNames` the names as they are written
  ([096](../specs/096-index-members/spec.md)).
- A member of an index may be a call (`IndexMember.Call`), whose `Name` is the text of the call and of no member. What asks
  which members an index reads takes `ReadNames`, `NamedMembers` or `WrittenNames`; of an `IndexColumn`, `ReadColumns`, as
  its `Column` is null. `IndexCall` judges the call, once the functions of every file are known: before `ModuleFunctions`
  gave them, `IndexDefinitions` leaves such an index out. A `unique` with a call is in `EntityModel.Indexes`, and what
  matches keys asks `UniqueIndexesOverMembers` ([101](../specs/101-index-functions/spec.md)).
- A member of an index may be computed (`IndexMember.Computed`), by a member of the row in a schema and by the expression itself in a
  migration. `ComputedIndexMembers` resolves the names once the bodies are known, and the expression goes through the reader of
  `.goml` before the SQL is written, so that the schema and the replay make one text. Its parentheses are `ExpressionGroups`'s and not
  those that were written. `unique(net)` is read as a constraint and becomes an index there
  ([106](../specs/106-extensions/spec.md)).
- "Kept" has two meanings. `PropertyModel.Kept` and `ColumnDef.Kept` are what the database computes of a member with `@stored`
  ([116](../specs/116-stored-members/spec.md)); `KeptColumn` and `KeptEntity` are what `keep` of a migration set aside. In the
  authoring of migrations the first is `Computed`. A member of an entity with `Kept` is in the table and in no list of columns that a
  statement writes or an entity reads.
- A `postgres::no_overlap` is an `IndexModel` too (`IsNoOverlap`, with `Per`, `Start` and `End`), as its members, condition, name
  and removal are those of an index. In SQL it is an `IndexDef` with a `Period`, and a constraint: what writes the indexes of a
  table leaves it out or writes it as one. `NoOverlapRules` judges it ([108](../specs/108-no-overlap/spec.md),
  [115](../specs/115-inclusive-end/spec.md)).
- `across_tenants: true` of a `unique` or a `no_overlap` is for `PolicyWarnings` alone. A migration refuses it, and `create` and
  `status` compare definitions (`ComparedConstraint`, `IndexDefinitions`), which do not have it. Two models compared as records would differ by it ([118](../specs/118-across-tenants/spec.md)).
- A reference may name any primary key or unconditional `unique` of its target with `by (part [shared [with member]], …)`,
  including sharing every part (`ReferenceKeyClauseReader`, `TargetKeyMatcher`, `SharedReference`, `SharingAdvice` for
  what to write instead of a refused part, `ORM628`–`ORM631`; removed `Target(a: b)` and `foreign key` are `ORM105`).
  `@when_deleted` takes `delete`, `null`, and `restrict`, and `@checked_at` takes `commit`
  ([097](../specs/097-checked-at/spec.md)).
  In units and records, every reference is a typed key: parameters and records accept `Entity` or `Entity by (parts)`
  (`KeyParameters`, `RecordReferenceRules`, `ORM633`), comparisons require matching key types (`ORM634`/`ORM635`),
  mutations write whole keys or own parts via `alias.ref.part = value` (`ReferenceAssignmentShape`, `ORM636`; a `null` beside
  a value is told by `WrittenReferenceParts` once the block is translated, as only then it is known that a value is never null), and
  an `insert` `with` binding holds the primary key (`BoundValue`, `WithBindingValidator`, `ORM637`)
  ([086](../specs/086-relations/spec.md)).
- Ask `GoodbType` what a type can do (`CanIdentify`, `IsComparable`, `IsSortable`, `IsSmall`), and never compare its
  name. `Json`, `JsonText`, `Bytes` and the collections of values each lack some of it.
- `unique` with `where:` is an index (`EntityModel.Indexes`) and never a constraint. No foreign key, `Map` key or
  `GetAsync` may rely on it ([063](../specs/063-indexes/spec.md)).
- `WrittenFunctions` judges the body of each function that is written in GoodbQL once, after those that it calls, and tells
  its errors there. A call of one with an error says nothing more ([103](../specs/103-functions-in-goodbql/spec.md)).
- A member of an `extension` is a `WrittenFunction` of `this`, and `FunctionCallTranslator` writes it as it writes a call. Which
  one a name means takes the type of what is before it, which only judging a body finds: `WrittenFunctions` judges the bodies
  again, in an order that knows the members that the last round found, until none is new. A project without an `extension`
  takes one round. A scalar is known by its name alone where a value is read, so two modules with one name are refused
  ([106](../specs/106-extensions/spec.md)).
- How often a `let` is read, and whether the rows of a query are held, is decided before anything has a type, and a path that ends
  in the name of a computed member may be a column. `UnitPlanning` plans the unit with what is known, and again where such a
  name turned out to be a member. A member is told to `CalledFunctions` before its value is judged, also where that is refused:
  the refusal may be of the plan that did not know it ([106](../specs/106-extensions/spec.md)).
- `RowMembers` finds what extensions compute of a row, also by what the entity extends. `JudgedRowScope` judges its body once, by
  itself. Where a unit reads it, `BodyRow` puts the path that was written there in the place of `this`, so `s.customer.full_name`
  makes the one join that `s.customer.first` makes. `ComputedSelection`
  rewrites a list or a shape that names one as a named value, before anything else reads it. `this` is recorded as no name: it has no
  declaration that an editor could show ([106](../specs/106-extensions/spec.md)).
- `DefaultCall` judges the call of a function in `@default`, and `ModuleFunctions` says which functions a file may call.
  The function is that of the module where the default is written, also for a `trait` that another module extends
  (`SchemaCallModules`, which does it for an index too, [072](../specs/072-defaults-across/spec.md)).
- `SameAssignmentExpander` copies the assignments of `same` with their positions, so that an error points at what the
  user wrote ([083](../specs/083-matched-by/spec.md)). Keep the position in any other expansion too.

## Generated C#

- Every generated type takes `TypeAccessibility` from `ProjectSettings`. The records of results are written by
  `UnitWriter.WriteRecords` alone ([060](../specs/060-internal-types/spec.md)).
- `ReferenceKeyTypes` is the single source of truth for generated key structs (`<Entity>Key : IEntityKey<Entity>` for
  every PK including single-part, `<Entity>By<Parts>` for alternate unconditional uniques that do not hold the whole PK)
  and reference key resolution; `KeyJsonConverterEmitter` writes their reflection-free `JsonConverter<T>`s;
  `EntityBindingEmitter` writes zero-boxing `{Module}KeyExtensions.GetAsync`; `KeyTypeCollisionRules` (and
  `EntityMemberNames.NamedAsKeyTypes` for self-named members) reports and suppresses `ORM632` / `ORM343` / `ORM131`
  ([086](../specs/086-relations/spec.md)).
- A new generated type or file name has to be known to `GeneratedNameRules` (`ORM548`). Otherwise the user sees
  `CS0101`, or the generator fails with `CS8785`.
- A new member of `ISession` hides the unit of the same name, so it goes in `UnitNameRules` as well.
- Names that the generator declares in a method start with `__` (`ReservedNames`).
- The signature of a unit is derived once, in `UnitSignature`, for the generator and for a hover.

## A change of syntax touches

The parser, both Tree-sitter grammars and the TextMate ones ([editors](editors.md)), completion, hover, `llms.txt`, the
guides in `docs/guides/`, `tooling/RELEASES.md`, and the converter when a form goes away. A new error is in
[diagnostics](diagnostics.md).
