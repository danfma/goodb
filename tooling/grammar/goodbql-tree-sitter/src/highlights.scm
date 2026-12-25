; GoodbQL highlight queries (Feature 011). Canonical source — kept in sync with the
; Zed copy under tooling/zed-goodbql/languages/goodbql/highlights.scm.
; Ordering matters: of two patterns that capture one node the LATER wins, so the generic (identifier) @variable comes
; first and the specific captures after it.

; Generic identifier fallback (aliases, values, references)
(identifier) @variable

; Members: what follows a dot, and a name that can only be one. A name alone in an expression is a parameter, a `let` or
; a `with` binding, which only the language server tells apart.
(member_expression (expression) (identifier) @property)
(qualified_identifier (identifier) (identifier) @property)
(shape_field . (expression (identifier) @property) .)
(shape_field member: (qualified_identifier (identifier) @property))
(assignment (identifier) @property . ["=" "+=" "-="])

; Keywords
[
  "module"
  "entity"
  "query"
  "mutation"
  "group"
  "from"
  "where"
  "select"
  "insert"
  "update"
  "delete"
  "with"
  "returning"
  "set"
  "order"
  "by"
  "ascending"
  "descending"
  "skip"
  "take"
  "when"
  "in"
  "is"
  "not"
  "null"
  "into"
  "optional"
  ; 026: values, joins and distinct
  "let"
  "join"
  "left"
  "distinct"
  ; 012: schema vocabulary
  "scalar"
  "extending"
  "abstract"
  "on"
  ; 035: a name for a type, and members that entities reuse
  "alias"
  "trait"
  ; 023: upsert
  "conflict"
  "ignore"
] @keyword

; 029: written over what the schema fills
((assignment modifier: (identifier) @keyword)
  (#eq? @keyword "overwrite"))

; Annotations (028): `@unique`, `@max_length(…)`, `@column(…)`, …
(annotation "@" @attribute)
(annotation name: (identifier) @attribute)
(argument name: (identifier) @property)
(collection_option name: (identifier) @property)
(option_member member: (identifier) @property)
(option_member "desc" @keyword)

; Operators
(binary_operator) @operator
"!" @operator
"=" @operator
"+=" @operator
"=>" @operator
"?." @operator
"-=" @operator
"?" @operator
(negation_expression "-" @operator)
(prefix_expression ["+" "~"] @operator)

; Text methods
(call_expression function: (member_expression (identifier) @function .))

; The standard library
(builtin_call "std::now" @function.builtin)

; Literals
(string_literal) @string
(number_literal) @number
(boolean_literal) @constant.builtin.boolean

; Comments
(comment) @comment

; Types / entity names (strong distinction — FR-003 priority). The name itself is captured, not the node around it,
; which the fallback would override.
(primitive_type) @type.builtin
(type_identifier (identifier) @type)
(scalar_definition name: (identifier) @type)
(entity_definition (identifier) @type)
(extends_clause (identifier) @type)
; A source of one name is an entity; a path is a collection of a row (026).
(from_clause "in" . (qualified_identifier . (identifier) @type .))
(join_clause "in" . (identifier) @type)
(insert_statement "insert" . (identifier) @type)
(update_statement "update" . (identifier) @type)
(delete_statement "delete" . (identifier) @type)
(into_clause (qualified_identifier (identifier) @type))
(alias_definition name: (identifier) @type)
(trait_definition name: (identifier) @type)

; Unit names: each becomes a method
(query_definition "query" . (identifier) @function)
(mutation_definition "mutation" . (identifier) @function)

; Group names (022): a group becomes a property of the session
(group_definition name: (identifier) @property)

; Declared member / field names
(member_declaration name: (identifier) @property)
(shape_field name: (identifier) @property)

; Parameters: where a name can only be one. Elsewhere a name alone is a parameter or a `with` binding, which the
; syntax does not tell apart.
(parameter name: (identifier) @variable.parameter)
(when_clause (identifier) @variable.parameter)
(lambda_expression parameter: (identifier) @variable.parameter)
(page_bound (identifier) @variable.parameter)
(membership_expression (identifier) @variable.parameter)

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
  "<"
  ">"
  "["
  "]"
] @punctuation.bracket
