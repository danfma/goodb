; GOML outline queries (Feature 085). Canonical source — kept in sync with the
; Zed copy under tooling/zed-goodbql/languages/goml/outline.scm.

(module_declaration "module" @context name: (identifier) @name) @item
(create_module "create" @context "module" @context name: (identifier) @name) @item
(alter_module "alter" @context "module" @context name: (identifier) @name) @item
(create_entity "entity" @context (entity_name name: (identifier) @name)) @item
(alter_entity "alter" @context "entity" @context (entity_name name: (identifier) @name)) @item
(member_declaration name: (identifier) @name) @item
(rules_block "rules" @name) @item
(declare_session "session" @context name: (identifier) @name) @item
(declare_function (function_definition "function" @context name: (identifier) @name)) @item
(declare_view "view" @context (entity_name name: (identifier) @name)) @item
(external_view "view" @context (entity_name name: (identifier) @name)) @item
(declare_statement "declare" @name) @item
(sql_block "sql" @name) @item
