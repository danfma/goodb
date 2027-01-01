; GoodbQL outline queries (Feature 085). Canonical source — kept in sync with the
; Zed copy under tooling/zed-goodbql/languages/goodbql/outline.scm.

(module_declaration "module" @context (identifier) @name) @item
(scalar_definition "scalar" @context name: (identifier) @name) @item
(alias_definition "alias" @context name: (identifier) @name) @item
(session_definition "session" @context name: (identifier) @name) @item
(trait_definition "trait" @context name: (identifier) @name) @item
(record_definition "record" @context name: (identifier) @name) @item
(view_definition "view" @context name: (identifier) @name) @item
(external_view_definition "view" @context name: (identifier) @name) @item
(entity_definition "entity" @context (identifier) @name) @item
(member_declaration name: (identifier) @name) @item
(rules_block "rules" @name) @item
(function_definition "function" @context name: (identifier) @name) @item
(type_extension_definition "extension" @context type: (_) @name) @item
(computed_member name: (identifier) @name) @item
(group_definition "group" @context name: (identifier) @name) @item
(query_definition "query" @context (identifier) @name) @item
(mutation_definition "mutation" @context (identifier) @name) @item
