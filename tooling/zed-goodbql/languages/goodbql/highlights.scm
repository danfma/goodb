; GoodbQL highlight queries (Feature 011). Canonical source — kept in sync with the
; Zed copy under tooling/zed-goodbql/languages/goodbql/highlights.scm.
; Ordering matters: Zed/Tree-sitter use first-match-wins, so specific captures come
; BEFORE the generic (identifier) @variable fallback at the end.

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
  "constraint"
  "annotation"
  "on"
  "as"
  ; 023: upsert
  "conflict"
  "ignore"
  ; 027: database names
  "db"
] @keyword

; Constraint / annotation names read like calls (012): `unique`, `max_length`, `column`, …
(constraint_statement name: (identifier) @function)
(annotation_statement name: (identifier) @function)

; Operators
(binary_operator) @operator
"!" @operator
"=" @operator
"+=" @operator
"=>" @operator
"-=" @operator
"?" @operator
(negation_expression "-" @operator)

; Text methods
(call_expression function: (member_expression (identifier) @function .))

; Literals
(string_literal) @string
(number_literal) @number
(boolean_literal) @constant.builtin.boolean

; Comments
(comment) @comment

; Types / entity names (strong distinction — FR-003 priority)
(primitive_type) @type.builtin
(type_identifier) @type
(entity_definition (identifier) @type)
(into_clause (qualified_identifier) @type)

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

; Generic identifier fallback (aliases, values, references) — MUST be last
(identifier) @variable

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
