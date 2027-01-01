; GoodbQL highlight queries (Feature 011). Canonical source — kept in sync with the
; Zed copy under tooling/zed-goodbql/languages/goodbql/highlights.scm.
; Ordering matters: of two patterns that capture one node the LATER wins, so the generic (identifier) @variable comes
; first and the specific captures after it.

; Generic identifier fallback (aliases, values, references)
(identifier) @variable

; A name alone in an expression holds a value: it is a parameter, a `let` or a `with` binding, which only the language server
; tells apart. The theme that Zed comes with gives `variable.parameter` the color of `property`, so the last capture, which
; Zed tries first, is another. A theme that has `variable` and not `variable.special` gives the color of `variable`.
(expression (identifier) @variable.parameter @variable.special)

; What a member is read of, and what is given back whole, is taken for a row. It may be a `let` instead (`select score`, or
; `owner.name` where `owner` is a `let` of a row), which only the language server tells apart.
(member_expression . (expression (identifier) @variable))
(select_clause (expression (identifier) @variable))
(returning_clause (expression (identifier) @variable))
(mutation_statement (order_by_clause (order_term (expression (identifier) @variable))))

; A row has no methods: what stands before the name of a call (`billing.net(x)`) is no row.
(call_expression function: (member_expression . (expression (identifier) @variable.parameter @variable.special)))

; A name in the condition of a `@check` is a member. A query cannot ask for any depth, so it asks for those in use, and a
; name under more than eight operators is taken for a value. The queries of migrations repeat this block.
(argument (expression (identifier) @property))
(argument (expression (_ (expression (identifier) @property))))
(argument (expression (_ (expression (_ (expression (identifier) @property))))))
(argument (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))))))

; Members: what follows a dot, and a name that can only be one.
(member_expression (expression) (identifier) @property)
(qualified_identifier (identifier) (identifier) @property)
(shape_field . (expression (identifier) @property) .)
(shape_field member: (qualified_identifier (identifier) @property))
(assignment (identifier) @property . ["=" "+=" "-=" "??="])

; Keywords
[
  "module"
  "entity"
  "stream"
  "query"
  "mutation"
  "group"
  "from"
  "where"
  ; 102: one more way to pass the filter above it
  "or"
  "select"
  "insert"
  "update"
  "delete"
  ; 099: reads the query of a materialized view again
  "refresh"
  "concurrently"
  "with"
  "returning"
  "set"
  "order"
  "by"
  "ascending"
  "descending"
  "skip"
  "take"
  "pick"
  "per"
  ; 121: row locks
  "lock"
  "to"
  "read"
  "locked"
  "nowait"
  "when"
  "in"
  "is"
  "not"
  "null"
  "into"
  ; 026: values, joins and distinct
  "let"
  "join"
  "left"
  "distinct"
  "one"
  ; 098: one more query of a source
  "also"
  ; 012: schema vocabulary
  "scalar"
  "extending"
  "abstract"
  "external"
  "on"
  ; 035: a name for a type, and members that entities reuse
  "alias"
  "trait"
  ; 048: the members of the items of a collection
  "record"
  ; 099: a query that is read as an entity is
  "view"
  ; 042: a function of the database
  "function"
  ; 041: what a session holds
  "session"
  ; 083: matched by … else
  "matched"
  "else"
  "discard"
  "keep"
  "same"
  "except"
  "if"
  ; 070: commands that are all or nothing
  "atomic"
  ; 089: reading a typed value inside a Json document
  "as"
] @keyword

(atomic_block "mode" @property)

; 029: written over what the schema fills
((assignment modifier: (identifier) @keyword)
  (#eq? @keyword "overwrite"))

; Annotations (028): `@unique`, `@max_length(…)`, `@column(…)`, …
; Extensions of PostgreSQL (043)
(extension_name (dialect) @constant.builtin)
(extension_name "extension" @keyword)
(extension_name name: (identifier) @constant)

(annotation "@" @attribute)
(annotation name: (identifier) @attribute)
(annotation (dialect) @constant.builtin)
(rules_block "rules" @keyword)
(rule_declaration name: (identifier) @keyword)
(rule_declaration (dialect) @constant.builtin)
(argument name: (identifier) @property)
(collection_option name: (identifier) @property)
(option_member member: (identifier) @property)
(option_member "desc" @keyword)
; 063: what an index says of its members and of its rows
(argument ["asc" "desc"] @keyword)
(argument ["where" "include"] @property)
(argument "include" (identifier) @property)
; 108: `per: room`, `per: (room, code)`.
(argument name: (identifier) (identifier) @property)
; 084, 086: `@when_deleted(restrict)` — read as a name so `restrict` stays free everywhere else.
((annotation name: (identifier) @attribute (argument_list (argument (expression (identifier) @keyword))))
  (#eq? @attribute "when_deleted")
  (#eq? @keyword "restrict"))
; 097: `@checked_at(commit)`, likewise.
((annotation name: (identifier) @attribute (argument_list (argument (expression (identifier) @keyword))))
  (#eq? @attribute "checked_at")
  (#eq? @keyword "commit"))
; 086: reference key clause `by (tenant_id shared with org_id, code)`
(reference_by_name member: (identifier) @property)
(reference_by_name subpart: (identifier) @property)
((reference_by_part shared: (identifier) @keyword)
  (#eq? @keyword "shared"))
(reference_by_part holder: (identifier) @property)
; 047: `from:` names an entity, the other options name members
((collection_option name: (identifier) @property (option_member member: (identifier) @type))
  (#eq? @property "from"))

; Operators
(binary_operator) @operator
((binary_operator) @keyword
  (#eq? @keyword "like"))
"!" @operator
"=" @operator
"+=" @operator
"??=" @operator
"?." @operator
"-=" @operator
"?" @operator
(negation_expression "-" @operator)
(prefix_expression ["+" "~"] @operator)

; What is called after a '.', a function of another module or of the language
(call_expression function: (member_expression (identifier) @function .))
((call_expression function: (member_expression (expression (identifier) @constant.builtin) (identifier) @function.builtin .))
  (#eq? @constant.builtin "std"))

; Functions of the database (042): the declaration, and a call with the module it names
(function_definition name: (identifier) @function)
(function_parameter name: (identifier) @variable.parameter @variable.special)

; The members that an extension computes of a type (106)
(type_extension_definition "extension" @keyword)
(computed_member name: (identifier) @property)
(function_target database: (identifier) @property)
(function_call function: (identifier) @function)

; Aggregate functions (087) and those of the language (105): built-in only when called
((function_call function: (identifier) @function.builtin)
  (#match? @function.builtin "^(count|any|all|sum|average|min|max|upper|lower|trim|starts_with|ends_with|contains|length|has_key|now|datetime|seconds|minutes|hours)$"))

; Literals
(string_literal) @string
(number_literal) @number
(boolean_literal) @constant.builtin.boolean
(null_literal "null" @constant.builtin)

; Comments
(comment) @comment

; Types / entity names (strong distinction — FR-003 priority). The name itself is captured, not the node around it,
; which the fallback would override.
(primitive_type) @type.builtin
(type_identifier (identifier) @type)
; The module in front of a name (049).
(type_identifier module: (identifier) @property)
(scalar_definition name: (identifier) @type)
(entity_definition (identifier) @type)
(extends_clause (identifier) @type)
(extends_clause module: (identifier) @property)
; A source of one name starting with a capital letter is an entity; a lowercase name is a let collection (087); a path
; is a collection of a row (026).
(from_clause "in" . (qualified_identifier . (identifier) @variable.parameter @variable.special .))
(from_clause "also" . (qualified_identifier . (identifier) @variable.parameter @variable.special .))
((from_clause "in" . (qualified_identifier . (identifier) @type .))
  (#match? @type "^[A-Z]"))
; 'in module.Entity' and 'in row.collection' are written alike: an entity starts with a capital letter.
((from_clause "in" . (qualified_identifier . (identifier) @property . (identifier) @type .))
  (#match? @type "^[A-Z]"))
(join_clause "in" . (qualified_identifier . (identifier) @type .))
; 'in module.Entity' and 'in row.reference' (120) are told apart in the same way.
((join_clause "in" . (qualified_identifier . (identifier) @property . (identifier) @type .))
  (#match? @type "^[A-Z]"))
(insert_statement "insert" . (identifier) @type)
(update_statement "update" . (identifier) @type)
(delete_statement "delete" . (identifier) @type)
; The module in front of an entity that is written to (049).
(insert_statement "." . (identifier) @type)
(insert_statement module: (identifier) @property)
(update_statement "." . (identifier) @type)
(update_statement module: (identifier) @property)
(delete_statement "." . (identifier) @type)
(delete_statement module: (identifier) @property)
(refresh_statement "refresh" . (identifier) @type)
(refresh_statement "." . (identifier) @type)
(refresh_statement module: (identifier) @property)
(option_member module: (identifier) @property)
(into_clause (qualified_identifier (identifier) @type))
(alias_definition name: (identifier) @type)
(trait_definition name: (identifier) @type)
(record_definition name: (identifier) @type)
(view_definition name: (identifier) @type)
(external_view_definition name: (identifier) @type)

; Unit names: each becomes a method
(query_definition "query" . (identifier) @function)
(mutation_definition "mutation" . (identifier) @function)

; Group names (022): a group becomes a property of the session
(group_definition name: (identifier) @property)

; Declared member / field names
(member_declaration name: (identifier) @property)
(shape_field name: (identifier) @property)
(group_key name: (identifier) @property)

; Names of values where they are not an expression: declared, or in a place that takes nothing else.
(parameter name: (identifier) @variable.parameter @variable.special)
(let_clause name: (identifier) @variable.parameter @variable.special)
(row_source list: (identifier) @variable.parameter @variable.special)
(with_clause "with" . (identifier) @variable.parameter @variable.special)
(when_clause (identifier) @variable.parameter @variable.special)
(page_bound (identifier) @variable.parameter @variable.special)
(membership_expression (identifier) @variable.parameter @variable.special)
; 093: `instant in zone name`, where `zone` is no name
(zone_expression zone: (identifier) @variable.parameter @variable.special)
(zone_expression word: (identifier) @keyword)

; Punctuation
[
  ";"
  ":"
  "::"
  "."
  ","
] @punctuation.delimiter

[
  "{"
  "}"
  "("
  ")"
  "<"
  ">"
  "["
  "]"
] @punctuation.bracket

; The value of the session (041): `session.name`.
((member_expression . (expression (identifier) @constant.builtin) (identifier) @variable.parameter @variable.special .)
  (#eq? @constant.builtin "session"))
((zone_expression zone: (qualified_identifier . (identifier) @constant.builtin . (identifier) @variable.parameter @variable.special .))
  (#eq? @constant.builtin "session"))
; That of another module (123): `module.session.name`. A member called `session` of a row reads as the same.
((member_expression . (expression (member_expression . (expression (identifier) @variable) "." (identifier) @constant.builtin .)) "." (identifier) @variable.parameter @variable.special .)
  (#eq? @constant.builtin "session"))
; The tree of a zone holds two names, and the third is a member of it.
((member_expression . (expression (zone_expression zone: (qualified_identifier . (identifier) . (identifier) @constant.builtin .))) "." (identifier) @variable.parameter @variable.special .)
  (#eq? @constant.builtin "session"))
