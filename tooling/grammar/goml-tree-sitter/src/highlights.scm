; Highlight queries for the Goodb Migration Language (.goml, Feature 031). Canonical source — kept in sync with the Zed
; copy under tooling/zed-goodbql/languages/goml/highlights.scm. What a schema also has is captured as
; tooling/grammar/goodbql-tree-sitter/src/highlights.scm does.
; Ordering matters: of two patterns that capture one node the LATER wins, so the generic (identifier) @variable comes
; first and the specific captures after it.

; Generic identifier fallback
(identifier) @variable

; The values and the rows of a data statement (031), captured as those of a mutation are.
(expression (identifier) @variable.parameter @variable.special)
(member_expression . (expression (identifier) @variable))
(call_expression function: (member_expression . (expression (identifier) @variable.parameter @variable.special)))
(member_expression (expression) (identifier) @property)
(qualified_identifier (identifier) (identifier) @property)
(assignment (identifier) @property . ["=" "+=" "-=" "??="])

; A name in the condition of a `@check` is a member. A query cannot ask for any depth, so it asks for those in use.
(argument (expression (identifier) @property))
(argument (expression (_ (expression (identifier) @property))))
(argument (expression (_ (expression (_ (expression (identifier) @property))))))
(argument (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))))
(argument (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (_ (expression (identifier) @property))))))))))))))))

; Keywords
[
  "module"
  "entity"
  "external"
  "adopt"
  "record"
  "create"
  "alter"
  "rename"
  "to"
  "keep"
  "restore"
  "drop"
  "declare"
  "run"
  "todo"
  "without"
  "transaction"
  "add"
  "remove"
  "constraint"
  "sql"
  "insert"
  "update"
  "delete"
  "where"
  "set"
  "when"
  "matched"
  "by"
  "else"
  "discard"
  "same"
  "except"
  "if"
  ; what the condition of a check is written with
  "in"
  "is"
  "not"
  "null"
  ; 089: reading a typed value inside a Json document
  "as"
  ; 099: the query of a view
  "from"
  "select"
  "join"
  "left"
  "let"
  "order"
  "ascending"
  "descending"
  "take"
  "skip"
  "pick"
  "per"
  "group"
  "into"
  "distinct"
  "one"
  "on"
  "also"
  "view"
] @keyword

((assignment modifier: (identifier) @keyword)
  (#eq? @keyword "overwrite"))

(dialect) @constant.builtin

; Annotations (028)
; Extensions of PostgreSQL (043)
(extension_name "extension" @keyword)
(extension_name name: (identifier) @constant)

(annotation "@" @attribute)
(annotation name: (identifier) @attribute)
(rules_block "rules" @keyword)
(rule_declaration name: (identifier) @keyword)
(rule_statement name: (identifier) @keyword)
(argument name: (identifier) @property)

; Operators
(binary_operator) @operator
((binary_operator) @keyword
  (#eq? @keyword "like"))
"!" @operator
"=" @operator
"+=" @operator
"??=" @operator
"-=" @operator
"?." @operator
"?" @operator
"-" @operator
(negation_expression "-" @operator)
(prefix_expression ["+" "~"] @operator)

; What is called after a '.', a function of another module or of the language
(call_expression function: (member_expression (identifier) @function .))
((call_expression function: (member_expression (expression (identifier) @constant.builtin) (identifier) @function.builtin .))
  (#eq? @constant.builtin "std"))
(function_call function: (identifier) @function)
((function_call function: (identifier) @function.builtin)
  (#match? @function.builtin "^(count|any|all|sum|average|min|max|upper|lower|trim|starts_with|ends_with|contains|length|has_key|now|datetime|seconds|minutes|hours)$"))
(membership_expression (identifier) @variable.parameter @variable.special)
; 093: `instant in zone name`, where `zone` is no name
(zone_expression zone: (identifier) @variable.parameter @variable.special)
(zone_expression word: (identifier) @keyword)

(insert_statement "insert" . (identifier) @type)
(update_statement "update" . (identifier) @type)
(delete_statement "delete" . (identifier) @type)

; What the rows that are there take of the language
(builtin_call "now" @function.builtin)

; Literals
(string_literal) @string
(number_literal) @number
(boolean_literal) @constant.builtin.boolean
(null_literal "null" @constant.builtin)

; Comments
(comment) @comment

; Types / entity names
(primitive_type) @type.builtin
(type_identifier (identifier) @type)
(entity_name name: (identifier) @type)

; Declared member names, and those a change names
(member_declaration name: (identifier) @property)
(collection_option name: (identifier) @property)
(option_member member: (identifier) @property)
(rename_change name: (identifier) @property)
(rename_change new_name: (identifier) @property)
(ending_change name: (identifier) @property)

; Punctuation
[
  ";"
  ":"
  "."
  ","
] @punctuation.delimiter

[
  "{"
  "}"
  "("
  ")"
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

"session" @keyword

; A function of the database (066), declared as a schema declares it.
"function" @keyword
(function_definition name: (identifier) @function)
(function_parameter name: (identifier) @variable.parameter @variable.special)
(function_target database: (identifier) @property)
(drop_function name: (identifier) @function)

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
(reference_by_part "with" @keyword)
(reference_by_part holder: (identifier) @property)

; The query of a view (099), captured as that of a schema is.
(from_clause (identifier) @variable)
(from_clause "in" . (qualified_identifier . (identifier) @variable.parameter @variable.special .))
(from_clause "also" . (qualified_identifier . (identifier) @variable.parameter @variable.special .))
((from_clause "in" . (qualified_identifier . (identifier) @type .))
  (#match? @type "^[A-Z]"))
((from_clause "in" . (qualified_identifier . (identifier) @property . (identifier) @type .))
  (#match? @type "^[A-Z]"))
(join_clause "in" . (qualified_identifier . (identifier) @type .))
; 'in module.Entity' and 'in row.reference' (120) are told apart in the same way.
((join_clause "in" . (qualified_identifier . (identifier) @property . (identifier) @type .))
  (#match? @type "^[A-Z]"))
(shape_field . (expression (identifier) @property) .)
(shape_field member: (qualified_identifier (identifier) @property))
(shape_field name: (identifier) @property)
(group_key name: (identifier) @property)
(let_clause name: (identifier) @variable.parameter @variable.special)
