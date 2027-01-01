; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------------------------------------------
ORM001  | GoodbQL | Error    | GoodbQL syntax error
ORM002  | GoodbQL | Error    | Link targets an undefined entity
ORM003  | GoodbQL | Error    | Unknown property type
ORM010  | GoodbQL | Error    | Query targets an undefined entity
ORM011  | GoodbQL | Error    | Unknown member
ORM012  | GoodbQL | Error    | Unknown name
ORM013  | GoodbQL | Error    | Database name collision
ORM020  | GoodbQL | Error    | Removed GoodbQL syntax
ORM021  | GoodbQL | Error    | Subject is missing an explicit alias
ORM022  | GoodbQL | Error    | Reference to an undeclared alias
ORM024  | GoodbQL | Error    | Member reference is not alias-qualified
ORM025  | GoodbQL | Error    | Clauses are out of canonical order
ORM026  | GoodbQL | Error    | Insert is missing a required member
ORM028  | GoodbQL | Error    | Duplicate member
ORM030  | GoodbQL | Error    | Constraint not applicable to member type
ORM031  | GoodbQL | Error    | Constraint references an unknown member
ORM032  | GoodbQL | Error    | Two things of one name in the database
ORM033  | GoodbQL | Error    | Unknown scalar base type
ORM034  | GoodbQL | Error    | Inheritance conflict
ORM036  | GoodbQL | Error    | Invalid annotation or constraint target
ORM037  | GoodbQL | Error    | Collection inside a collection
ORM038  | GoodbQL | Error    | Collection without a reference back to its owner
ORM039  | GoodbQL | Error    | Collection with more than one reference back to its owner
ORM041  | GoodbQL | Error    | Unsupported comparison
ORM043  | GoodbQL | Error    | Entity name declared by more than one module
ORM044  | GoodbQL | Error    | With binding of another type than the member
ORM045  | GoodbQL | Error    | With binding that is not one value
ORM046  | GoodbQL | Error    | DateTime literal that is not an instant
ORM047  | GoodbQL | Error    | Literal that is not a Decimal
ORM048  | GoodbQL | Error    | DateTime mixed with LocalDateTime
ORM049  | GoodbQL | Error    | now() assigned to a LocalDateTime
ORM050  | GoodbQL | Error    | Literal that is not a LocalDateTime
ORM051  | GoodbQL | Error    | Group inside a group
ORM052  | GoodbQL | Error    | Group name that is not snake_case
ORM053  | GoodbQL | Error    | Group and unit of one name
ORM054  | GoodbQL | Error    | Type of a group already taken
ORM055  | GoodbQL | Error    | Group or unit named like a member of the session
ORM056  | GoodbQL | Error    | Reserved unit name in a group
ORM057  | GoodbQL | Error    | Two units of one name in a group
ORM058  | GoodbQL | Error    | Value of another type than the member
ORM059  | GoodbQL | Error    | Clause the unit cannot use
ORM060  | GoodbQL | Error    | Name with a prefix
ORM061  | GoodbQL | Error    | Parameter that may be missing in a clause that does not depend on it
ORM062  | GoodbQL | Error    | Default of a parameter in a mutation
ORM063  | GoodbQL | Error    | Parameter without a default after one with a default
ORM064  | GoodbQL | Error    | Unusable name
ORM065  | GoodbQL | Error    | Invalid expression
ORM066  | GoodbQL | Warning  | Case changed for ASCII letters only on SQLite
ORM067  | GoodbQL | Warning  | Page without an order
ORM068  | GoodbQL | Error    | Negative page bound
ORM069  | GoodbQL | Error    | Invalid when
ORM070  | GoodbQL | Error    | Comparison of a value with itself
ORM071  | GoodbQL | Error    | Condition that reads no member
ORM072  | GoodbQL | Error    | Calculation that does not read the member it is named after
ORM090  | GoodbQL | Error    | Conflict target that is not a key
ORM091  | GoodbQL | Error    | Conflict key assigned on conflict
ORM092  | GoodbQL | Error    | Ignore in a binding
ORM093  | GoodbQL | Error    | Upsert form not supported
ORM095  | GoodbQL | Error    | Missing module declaration
ORM096  | GoodbQL | Error    | Reference to an abstract entity
ORM098  | GoodbQL | Error    | Relationship over an entity without a single-column key
ORM100  | GoodbQL | Error    | Module given two database schemas
ORM105  | GoodbQL | Error    | Removed declaration syntax
ORM106  | GoodbQL | Error    | Unknown annotation
ORM107  | GoodbQL | Error    | Repeated annotation
ORM108  | GoodbQL | Error    | Annotation with nothing after it
ORM109  | GoodbQL | Error    | Wrong annotation arguments
ORM115  | GoodbQL | Error    | Name that C# cannot take
ORM116  | GoodbQL | Error    | Column named like a system column of PostgreSQL
ORM117  | GoodbQL | Error    | Name reserved for generated code
ORM118  | GoodbQL | Error    | Wrong arguments of a constraint
ORM130  | GoodbQL | Error    | Parameter or binding declared twice
ORM131  | GoodbQL | Error    | Two generated types of one name
ORM132  | GoodbQL | Error    | Check that a database cannot run
ORM133  | GoodbQL | Error    | Entity without a column
ORM140  | GoodbQL | Error    | Not supported yet
ORM141  | GoodbQL | Error    | Member of an optional side without ?.
ORM142  | GoodbQL | Error    | Needless ?.
ORM143  | GoodbQL | Error    | Invalid use of a collection
ORM144  | GoodbQL | Error    | Order key that distinct does not select
ORM150  | GoodbQL | Error    | Returning that cannot tell a missing row
ORM155  | GoodbQL | Error    | Member the database cannot fill
ORM156  | GoodbQL | Error    | Member that cannot take that default
ORM157  | GoodbQL | Error    | Member that cannot be a version
ORM158  | GoodbQL | Error    | Assignment to a member that is filled
ORM159  | GoodbQL | Error    | Misplaced overwrite
ORM160  | GoodbQL | Error    | Conflict that can never happen
ORM165  | GoodbQL | Error    | Reference to a key that cannot be held
ORM166  | GoodbQL | Error    | Reference to an entity without a key
ORM175  | GoodbQL | Error    | List without an order
ORM176  | GoodbQL | Error    | Member that cannot order a list
ORM177  | GoodbQL | Error    | Map without a key
ORM178  | GoodbQL | Error    | Member that cannot be the key of a map
ORM179  | GoodbQL | Error    | Map key that two elements can share
ORM180  | GoodbQL | Error    | Type that cannot be the key of a map
ORM181  | GoodbQL | Error    | List of an element without a primary key
ORM230  | GoodbQL | Error    | Migration syntax error
ORM231  | GoodbQL | Error    | Two migrations with one number
ORM232  | GoodbQL | Error    | Gap in the numbers of migrations
ORM233  | GoodbQL | Error    | A migration name that cannot be used
ORM234  | GoodbQL | Error    | Lock and migrations disagree
ORM235  | GoodbQL | Warning  | Stale hash in the lock of migrations
ORM236  | GoodbQL | Error    | Statement that does not fit the schema
ORM237  | GoodbQL | Error    | Todo left in a migration
ORM238  | GoodbQL | Error    | Invalid sql block
ORM239  | GoodbQL | Error    | Data statement that does not compile
ORM240  | GoodbQL | Error    | Applied migration changed
ORM241  | GoodbQL | Error    | Applied migration without a file
ORM242  | GoodbQL | Error    | The order of this database does not replay
ORM243  | GoodbQL | Error    | No SQL for this database
ORM244  | GoodbQL | Error    | Existing rows refuse
ORM245  | GoodbQL | Error    | Destructive migration
ORM246  | GoodbQL | Error    | History of an older shape
ORM247  | GoodbQL | Error    | Migration without a transaction
ORM248  | GoodbQL | Error    | Migrations of a newer language
ORM249  | GoodbQL | Error    | A rebuild or a drop would lose something
ORM250  | GoodbQL | Error    | Baseline or mark refused
ORM251  | GoodbQL | Error    | Statement failed when applied
ORM252  | GoodbQL | Error    | Extension in another schema
ORM253  | GoodbQL | Error    | No right over an extension
ORM254  | GoodbQL | Error    | Extension that the server does not have
ORM255  | GoodbQL | Error    | Change of column type to write by hand
ORM270  | GoodbQL | Error    | Text that is not a Uuid
ORM271  | GoodbQL | Error    | Text that is not a DateTime
ORM272  | GoodbQL | Error    | Text that is not a LocalDateTime
ORM273  | GoodbQL | Error    | Text that is not a Date
ORM274  | GoodbQL | Error    | Text that is not a Time
ORM290  | GoodbQL | Error    | Text that is not a JSON document
ORM300  | GoodbQL | Error    | Invalid option of a collection
ORM301  | GoodbQL | Error    | Owner that is no reference back
ORM302  | GoodbQL | Error    | Set of an element without a key
ORM303  | GoodbQL | Error    | Shape of a Set without its key
ORM304  | GoodbQL | Error    | Member that cannot stand for the elements
ORM310  | GoodbQL | Error    | List with an index and an order
ORM311  | GoodbQL | Error    | Member that cannot keep the position
ORM312  | GoodbQL | Error    | Invalid start of a list
ORM313  | GoodbQL | Error    | Position that no insert could compute
ORM314  | GoodbQL | Error    | Conflict on a position left out
ORM320  | GoodbQL | Error    | Alias of a type that does not exist
ORM321  | GoodbQL | Error    | Alias of itself
ORM322  | GoodbQL | Error    | Optional type in an alias
ORM323  | GoodbQL | Error    | Name of a type that something else has
ORM324  | GoodbQL | Error    | Trait used as a type
ORM330  | GoodbQL | Error    | Type that a collection of values cannot hold
ORM331  | GoodbQL | Error    | Scalar with constraints in a collection of values
ORM332  | GoodbQL | Error    | Annotation of one value over a collection
ORM333  | GoodbQL | Error    | Collection of values that may be missing
ORM340  | GoodbQL | Error    | Key that leads back to itself
ORM341  | GoodbQL | Error    | One column name for several columns
ORM342  | GoodbQL | Error    | Several columns where one value is expected
ORM343  | GoodbQL | Error    | Entity named as the key type of another
ORM345  | GoodbQL | Warning  | Column that a key does not name
ORM350  | GoodbQL | Error    | Shared part that the target does not have
ORM351  | GoodbQL | Error    | Member that cannot hold a shared part
ORM352  | GoodbQL | Error    | Reference key without a primary or unique constraint
ORM370  | GoodbQL | Error    | Invalid function declaration
ORM371  | GoodbQL | Error    | Function name taken
ORM372  | GoodbQL | Error    | Unknown function
ORM373  | GoodbQL | Error    | Arguments that do not fit the function
ORM374  | GoodbQL | Error    | Function not called here
ORM375  | GoodbQL | Error    | Query without from
ORM355  | GoodbQL | Error    | Invalid session value
ORM356  | GoodbQL | Error    | Session value that no declaration gives
ORM357  | GoodbQL | Error    | Session value where it is not read
ORM358  | GoodbQL | Error    | Invalid policy
ORM359  | GoodbQL | Error    | Two names for one policy
ORM360  | GoodbQL | Warning  | Reference that a policy does not reach
ORM361  | GoodbQL | Warning  | Unique value across tenants
ORM520  | GoodbQL | Error    | Invalid role of a policy
ORM521  | GoodbQL | Error    | A policy for a role without one for every role
ORM522  | GoodbQL | Error    | Two policies under one name
ORM523  | GoodbQL | Error    | Role of a policy that is not in the database
ORM380  | GoodbQL | Error    | Unknown database
ORM381  | GoodbQL | Error    | Annotation that takes no database
ORM382  | GoodbQL | Error    | Unknown annotation of a database
ORM385  | GoodbQL | Error    | Extension without its database
ORM386  | GoodbQL | Error    | Invalid extension declaration
ORM387  | GoodbQL | Error    | One extension with two schemas
ORM390  | GoodbQL | Error    | Column type without a database
ORM391  | GoodbQL | Error    | Column type of SQLite
ORM392  | GoodbQL | Error    | Invalid column type
ORM393  | GoodbQL | Error    | Column type that does not fit
ORM394  | GoodbQL | Error    | Two column types for one column
ORM395  | GoodbQL | Error    | Invalid C# name
ORM396  | GoodbQL | Error    | Type of the user in a collection of values
ORM397  | GoodbQL | Error    | One scalar with two C# types
ORM398  | GoodbQL | Error    | Type of the user as a number of rows
ORM400  | GoodbQL | Error    | 'into' after one member
ORM401  | GoodbQL | Error    | 'into' that builds nothing
ORM405  | GoodbQL | Error    | Item of a map that cannot be read
ORM406  | GoodbQL | Error    | Invalid 'from:' or 'value:' of a collection
ORM407  | GoodbQL | Error    | Unusable value member of a collection
ORM408  | GoodbQL | Error    | Write to values that are read from an entity
ORM409  | GoodbQL | Error    | Shape of a collection of values
ORM410  | GoodbQL | Error    | Invalid option of a collection with a table
ORM411  | GoodbQL | Error    | Bag with a table
ORM412  | GoodbQL | Error    | Entity in a collection with a table
ORM413  | GoodbQL | Error    | Invalid record
ORM414  | GoodbQL | Error    | Record outside a collection with a table
ORM415  | GoodbQL | Error    | Collection with a table in an entity without a key
ORM416  | GoodbQL | Error    | Two members of a collection's table with one name
ORM418  | GoodbQL | Error    | Collection between a column and a table
ORM425  | GoodbQL | Error    | Value that '@one_of' does not list
ORM490  | GoodbQL | Error    | Invalid row lock
ORM491  | GoodbQL | Error    | Query that cannot lock its rows
ORM492  | GoodbQL | Error    | Row lock where there is none
ORM493  | GoodbQL | Error    | Row that cannot be locked
ORM494  | GoodbQL | Error    | Row lock on SQLite
ORM495  | GoodbQL | Error    | Unknown accessibility of the generated types
ORM500  | GoodbQL | Error    | Unknown language of a check
ORM501  | GoodbQL | Error    | SQL of a check is a text
ORM502  | GoodbQL | Error    | SQL check without a name
ORM503  | GoodbQL | Error    | SQL that leaves its parentheses
ORM504  | GoodbQL | Error    | SQL check on a scalar
ORM430  | GoodbQL | Error    | 'external' without an entity or a view
ORM431  | GoodbQL | Error    | Extending an external entity
ORM432  | GoodbQL | Error    | Managed and external under one name
ORM433  | GoodbQL | Error    | Policy on an external entity
ORM434  | GoodbQL | Error    | Alias with the name of a module
ORM435  | GoodbQL | Error    | Extending that leads back to itself
ORM436  | GoodbQL | Error    | External table that differs from its declaration
ORM440  | GoodbQL | Error    | 'struct' is called 'record'
ORM441  | GoodbQL | Error    | Record where it cannot be
ORM442  | GoodbQL | Error    | Rows from something that is no list of records
ORM443  | GoodbQL | Error    | Insert from a list that cannot be
ORM444  | GoodbQL | Error    | Unknown member of a record
ORM445  | GoodbQL | Error    | Member of an item that the conflict cannot read
ORM508  | GoodbQL | Error    | A member that cannot be in an index
ORM509  | GoodbQL | Error    | A condition that no index can have
ORM510  | GoodbQL | Error    | An access method, include, nulls or database that an index cannot take
ORM511  | GoodbQL | Error    | Condition of no partial unique index
ORM512  | GoodbQL | Error    | Two partial unique indexes fit the conflict target
ORM514  | GoodbQL | Error    | A condition on a conflict target that is a constraint
ORM525  | GoodbQL | Error    | Argument of a default that is no literal
ORM526  | GoodbQL | Error    | Conflict over a key that a function fills
ORM530  | GoodbQL | Warning  | Carriage return in a text
ORM535  | GoodbQL | Error    | Invalid command of a policy
ORM540  | GoodbQL | Error    | Unknown mode of an atomic block
ORM541  | GoodbQL | Error    | Atomic block in an atomic block
ORM542  | GoodbQL | Error    | Atomic block in a query
ORM543  | GoodbQL | Error    | Atomic block without a command to end it
ORM548  | GoodbQL | Error    | Two generated names that are one
ORM551  | GoodbQL | Error    | Index on an external entity
ORM552  | GoodbQL | Error    | Collection with a table under a policy of one command
ORM554  | GoodbQL | Error    | Table without the policy of its entity
ORM555  | GoodbQL | Error    | List parameter of an entity
ORM564  | GoodbQL | Error    | Unknown value of GoodbDatabases
ORM568  | GoodbQL | Error    | Size that is not one
ORM569  | GoodbQL | Error    | Size where none is taken
ORM570  | GoodbQL | Error    | Rule that the size makes useless or impossible
ORM574  | GoodbQL | Error    | Index of the database differs
ORM575  | GoodbQL | Error    | Adopted index differs
ORM578  | GoodbQL | Error    | Ordered insert takes its item alone
ORM579  | GoodbQL | Error    | 'order by' without an insert from a list and 'returning'
ORM580  | GoodbQL | Error    | Ordered insert into an entity without a primary key
ORM581  | GoodbQL | Error    | 'else keep' without 'returning'
ORM582  | GoodbQL | Error    | 'matched by' target cannot match every item of a list
ORM583  | GoodbQL | Error    | Invalid 'force:' of a policy
ORM584  | GoodbQL | Error    | Invalid 'stream' modifier
ORM585  | GoodbQL | Warning  | Mutation that may stay half written
ORM590  | GoodbQL | Error    | Invalid 'matched by' or 'else' clause
ORM591  | GoodbQL | Error    | 'except' names a member that is not copied
ORM592  | GoodbQL | Error    | Primary key assigned in 'else update'
ORM593  | GoodbQL | Error    | Stored value copied to a new row
ORM594  | GoodbQL | Error    | Invalid condition or fallback in 'else'
ORM595  | GoodbQL | Error    | Invalid '@when_deleted' rule
ORM596  | GoodbQL | Error    | '@when_deleted(null)' cannot null this reference
ORM597  | GoodbQL | Error    | '@when_deleted(null)' with shared columns requires PostgreSQL alone
ORM598  | GoodbQL | Error    | Foreign key of the database differs
ORM610  | GoodbQL | Error    | Invalid aggregate argument
ORM611  | GoodbQL | Error    | Incompatible aggregate value type
ORM612  | GoodbQL | Error    | Aggregate function not allowed here
ORM613  | GoodbQL | Error    | Unsupported aggregate on a collection of values
ORM614  | GoodbQL | Error    | Schema function named like an aggregate function
ORM615  | GoodbQL | Error    | Invalid 'group' clause
ORM616  | GoodbQL | Error    | Invalid grouping key or grouped rows
ORM617  | GoodbQL | Error    | Invalid use of grouped scope
ORM618  | GoodbQL | Error    | Unsupported clause in query over a group
ORM619  | GoodbQL | Error    | Aggregate requires a group or rowless query
ORM620  | GoodbQL | Error    | Member declared after 'rules'
ORM621  | GoodbQL | Error    | Second 'rules' block
ORM622  | GoodbQL | Error    | Empty 'rules' block
ORM623  | GoodbQL | Error    | Rule belongs on its member
ORM624  | GoodbQL | Error    | Annotation option belongs in 'rules'
ORM625  | GoodbQL | Error    | Invalid name of a foreign key
ORM626  | GoodbQL | Error    | Name of a foreign key where there is none
ORM627  | GoodbQL | Error    | Name of a foreign key of an external entity
ORM628  | GoodbQL | Error    | Invalid 'by' key clause
ORM629  | GoodbQL | Error    | Member cannot be part of a referenced key
ORM630  | GoodbQL | Error    | All-shared reference optionality mismatch
ORM631  | GoodbQL | Error    | '@column' on a reference with no column of its own
ORM632  | GoodbQL | Error    | Generated key type name collides
ORM633  | GoodbQL | Error    | Invalid key clause on a parameter or record
ORM634  | GoodbQL | Error    | Reference compared directly with a plain value
ORM635  | GoodbQL | Error    | Incompatible key types
ORM636  | GoodbQL | Error    | Invalid reference or reference-part assignment
ORM637  | GoodbQL | Error    | Insert binding holds primary key, not alternate key
ORM640  | GoodbQL | Error    | 'each' used where it is not taken
ORM641  | GoodbQL | Error    | 'each' after what is not a collection
ORM642  | GoodbQL | Error    | More than one member after 'each'
ORM643  | GoodbQL | Error    | 'each' without a member
ORM644  | GoodbQL | Error    | Group key named 'each'
ORM645  | GoodbQL | Error    | Constraint that the database lacks
ORM650  | GoodbQL | Error    | Invalid 'order by', 'take', or 'skip locked' on a command
ORM651  | GoodbQL | Error    | 'take' cannot be combined with 'matched by'
ORM652  | GoodbQL | Error    | 'update' with 'take' cannot write a collection table
ORM653  | GoodbQL | Error    | 'update' with 'take' requires a primary key
ORM654  | GoodbQL | Error    | 'skip locked' on SQLite
ORM655  | GoodbQL | Error    | Two items on one line without ';'
ORM656  | GoodbQL | Error    | Comma between items
ORM660  | GoodbQL | Error    | One scalar with two bases
ORM665  | GoodbQL | Error    | Table or column that the database lacks
ORM667  | GoodbQL | Error    | 'pick' without an order
ORM668  | GoodbQL | Error    | No cast between the two types
ORM669  | GoodbQL | Error    | Cast to the type that the value has
ORM670  | GoodbQL | Error    | JSON value requires 'as <Type>'
ORM671  | GoodbQL | Error    | Type not supported when reading a JSON value
ORM672  | GoodbQL | Error    | JSON key must be a text literal
ORM673  | GoodbQL | Error    | 'JsonText' cannot be read by key
ORM674  | GoodbQL | Error    | 'as' is not allowed here
ORM675  | GoodbQL | Error    | 'as' takes one value
ORM676  | GoodbQL | Error    | Writing inside a 'Json' document is not supported
ORM677  | GoodbQL | Error    | Unknown time zone
ORM678  | GoodbQL | Error    | Member of a DateTime without a time zone
ORM679  | GoodbQL | Error    | Invalid 'pick'
ORM680  | GoodbQL | Error    | Project that does not say its databases
ORM681  | GoodbQL | Error    | GoodbDatabase is called GoodbDatabases
ORM684  | GoodbQL | Error    | Invalid '@checked_at'
ORM685  | GoodbQL | Error    | '@checked_at(commit)' with '@when_deleted(restrict)'
ORM686  | GoodbQL | Error    | The queries of a source do not have the same members
ORM687  | GoodbQL | Error    | A query in parentheses does not select what a source is made of
ORM688  | GoodbQL | Error    | Invalid view
ORM689  | GoodbQL | Error    | View used as a table
ORM690  | GoodbQL | Error    | Server that is older than a view needs
ORM691  | GoodbQL | Error    | View that the database lacks or has otherwise
ORM692  | GoodbQL | Error    | Argument of the call of an index that is no member and no literal
ORM696  | GoodbQL | Error    | 'policy' in a project of SQLite alone
ORM697  | GoodbQL | Error    | Invalid refresh
ORM698  | GoodbQL | Error    | 'or where' where no filter is left out
ORM700  | GoodbQL | Error    | Function body that does more than compute
ORM701  | GoodbQL | Error    | Function that calls itself
ORM702  | GoodbQL | Error    | Function body of another type than its result
ORM703  | GoodbQL | Error    | Value that would be computed more than once
ORM704  | GoodbQL | Error    | Function call that becomes too large
ORM705  | GoodbQL | Warning  | 'unique' with and without 'distinct_nulls: false' over the same members
ORM706  | GoodbQL | Error    | 'across_tenants: true' where no rule crosses tenants
ORM699  | GoodbQL | Error    | Materialized view over a table with row level security
ORM707  | GoodbQL | Error    | 'one' of what may be several rows
ORM708  | GoodbQL | Error    | 'one' where there is no choice
ORM709  | GoodbQL | Error    | 'one' that is also a name
ORM710  | GoodbQL | Error    | Computed member that the database cannot keep
ORM711  | GoodbQL | Error    | 'on' that says a relation again
ORM712  | GoodbQL | Error    | Invalid 'after' in an 'order by'
