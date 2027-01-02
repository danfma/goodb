// Tree-sitter grammar for the Goodb Migration Language (.goml, Feature 031). It extends the grammar of schemas, so that
// members, types, annotations, values and expressions are read as they are there, and adds the statements of a
// migration. A grammar of its own keeps the words of migrations from being keywords in a .goql file. It follows the
// parser of the compiler (MigrationParser), which is what decides.
const goodbql = require('../goodbql-tree-sitter/grammar.js');

// The '{' of a 'sql' block, its body and its end. The body is an external token: one for each database, which says by
// whose rules it ends, and one for both (src/scanner.c).
const block = ($, body) => [
  '{',
  optional(field('body', alias(body, $.sql_body))),
  '}',
  $._end,
];

// `database::sql { … }`, which exists in that database only. Neither word is reserved.
const blockOf = ($, database, body) => seq(alias(database, $.dialect), '::', 'sql', ...block($, body));

module.exports = grammar(goodbql, {
  name: 'goml',

  // Line-end tokens (090) and the body of a 'sql' block up to the '}' that closes it (src/scanner.c). The last one is
  // used by no rule: it is valid only while tree-sitter recovers from an error, which is how the scanner knows to stay
  // out of it.
  externals: $ => [
    $._line_end,
    $._member_line_end,
    $._command_end,
    $._same_line,
    $._sql_body,
    $._sql_body_postgres,
    $._sql_body_sqlite,
    // Nothing, in front of a 'sql' block whose statement or change before it lacks its ';'.
    $._missing_semicolon,
    $._error_sentinel,
  ],

  // The conflicts of the base grammar are those of the assignments of a data statement.
  conflicts: ($, previous) => previous,

  rules: {
    // A statement or change ends with ';', a new line, before '}', or at EOF (090). The compiler also goes on where a
    // 'sql' block follows on the same line without ';', and so does highlighting via `_missing_semicolon`.
    _end: $ => choice(';', $._line_end, $._missing_semicolon),
    _member_end: $ => choice(';', $._member_line_end, $._missing_semicolon),
    _command_item_end: $ => choice(';', $._command_end, $._missing_semicolon),

    source_file: $ => seq(
      optional($.without_transaction),
      repeat($._statement),
    ),

    // A migration that was applied keeps `(…) also (…)`, as a source was written before 128.
    from_clause: $ => prec.right(seq(
      'from', $.identifier, 'in', $._query_source, repeat(seq('also', $._query_source)),
    )),

    without_transaction: $ => seq('without', 'transaction', $._end),

    _statement: $ => choice(
      $._structural_statement,
      $.module_declaration,
      $.declare_statement,
      $.data_statement,
      $.sql_block,
      $.todo_statement,
    ),

    // A statement over rows (031), written as that of a mutation, without its 'returning'.
    data_statement: $ => seq(
      choice($.insert_statement, $.update_statement, $.delete_statement),
      $._command_item_end,
    ),

    // What 'declare' may hold.
    _structural_statement: $ => choice(
      $.create_module,
      $.create_entity,
      $.create_extension,
      $.declare_session,
      $.drop_session,
      $.declare_function,
      $.drop_function,
      $.declare_view,
      $.external_view,
      $.drop_view,
      $.alter_module,
      $.alter_entity,
      $.alter_extension,
      $.rename_module,
      $.rename_entity,
      $.disposal_statement,
    ),

    // `module x;`, the scope of the names that follow.
    module_declaration: $ => seq('module', field('name', $.identifier), $._end),

    create_module: $ => seq(
      'create', 'module', field('name', $.identifier), optional($._inline_annotations), $._end,
    ),

    // Extensions of PostgreSQL (043).
    create_extension: $ => seq('create', $.extension_name, optional($._inline_annotations), $._end),

    alter_extension: $ => seq('alter', $.extension_name, optional($._inline_annotations), $._end),

    // `create session name: Type` and `alter session`, which restates the value whole (041).
    declare_session: $ => seq(
      choice('create', 'alter'),
      'session',
      field('name', $.identifier),
      ':',
      $.type_expression,
      optional('?'),
      optional($._inline_annotations),
      $._end,
    ),

    drop_session: $ => seq('drop', 'session', field('name', $.identifier), $._end),

    // `create function …` and `alter function …`, which restate the declaration whole as a schema writes it (066).
    declare_function: $ => seq(choice('create', 'alter'), $.function_definition),

    drop_function: $ => seq('drop', 'function', field('name', $.identifier), $._end),

    // `create view …` and `alter view …`, which restate the view whole as a schema writes it, and `adopt view …` of one that
    // the database has (099).
    declare_view: $ => seq(
      choice('create', 'alter', 'adopt'),
      optional($._annotations),
      'view',
      $.entity_name,
      '{',
      repeat($.query_statement),
      optional($.rules_block),
      '}',
      $._end,
    ),

    // `external view …`, of one that something else makes: its members, as those of an entity (099).
    external_view: $ => seq(
      'external',
      optional($._annotations),
      'view',
      $.entity_name,
      '{',
      repeat($.member_declaration),
      '}',
      $._end,
    ),

    drop_view: $ => seq('drop', 'view', $.entity_name, $._end),

    // `create`, or `external` and `adopt` of a table that the migrations do not make (049, 085).
    create_entity: $ => seq(
      choice('create', 'external', 'adopt'),
      optional($._annotations),
      'entity',
      $.entity_name,
      '{',
      repeat($.member_declaration),
      optional($.rules_block),
      '}',
      $._end,
    ),

    alter_module: $ => seq(
      'alter',
      'module',
      field('name', $.identifier),
      optional($._inline_annotations),
      choice(
        $._end,
        seq('{', 'remove', $.annotation, $._end, '}', $._end),
      ),
    ),

    alter_entity: $ => seq(
      'alter',
      optional($._annotations),
      'entity',
      $.entity_name,
      choice(
        $._end,
        seq('{', repeat($._change), '}', $._end),
      ),
    ),

    rename_module: $ => seq(
      'rename', 'module', field('name', $.identifier), 'to', field('new_name', $.identifier), $._end,
    ),

    rename_entity: $ => seq('rename', 'entity', $.entity_name, 'to', $.entity_name, $._end),

    disposal_statement: $ => seq(
      choice('keep', 'restore', 'drop'),
      choice(
        seq('module', field('name', $.identifier)),
        seq('entity', $.entity_name),
        $.extension_name,
      ),
      $._end,
    ),

    declare_statement: $ => seq(
      'declare',
      '{',
      repeat($._structural_statement),
      '}',
      $.run_block,
      $._end,
    ),

    run_block: $ => seq('run', '{', repeat(choice($.sql_block, $.todo_statement)), '}'),

    todo_statement: $ => seq('todo', $._end),

    // `sql { … }`, `postgres::sql { … }` and `sqlite::sql { … }`.
    sql_block: $ => choice(
      seq('sql', ...block($, $._sql_body)),
      blockOf($, 'postgres', $._sql_body_postgres),
      blockOf($, 'sqlite', $._sql_body_sqlite),
    ),


    // Name := [ module "." ] identifier
    entity_name: $ => seq(
      optional(seq(field('module', $.identifier), '.')),
      field('name', $.identifier),
    ),

    // --- The changes of 'alter entity' ------------------------------------

    _change: $ => choice(
      $.add_change,
      $.adopt_change,
      $.alter_change,
      $.restore_change,
      $.rename_change,
      $.ending_change,
      $.remove_change,
    ),

    // Unprefixed rule in `alter entity` (085): `unique(a, b)`, `postgres::policy(…)`.
    rule_statement: $ => choice(
      seq(field('name', $.identifier), $.argument_list),
      seq(
        alias($.identifier, $.dialect),
        '::',
        field('name', $.identifier),
        optional($.argument_list),
      ),
    ),

    add_change: $ => seq('add', choice($.member_declaration, seq($.rule_statement, $._end))),
    // An index that the database has already (063), or a column that it computes (116).
    adopt_change: $ => seq('adopt', choice($.member_declaration, seq($.rule_statement, $._end))),
    alter_change: $ => seq('alter', $.member_declaration),
    restore_change: $ => seq('restore', $.member_declaration),
    rename_change: $ => seq(
      'rename', field('name', $.identifier), 'to', field('new_name', $.identifier), $._end,
    ),
    ending_change: $ => seq(choice('keep', 'drop'), field('name', $.identifier), $._end),
    remove_change: $ => seq(
      'remove',
      choice($.rule_statement, $.annotation, seq('constraint', $.string_literal)),
      $._end,
    ),

    // `name: Type[?] [by (…)] {@annotation} [= value]`. A collection of values is a column (037); one of entities has
    // none, and is not written. `by (…)` states the key a reference refers to and any shared parts (086).
    member_declaration: $ => seq(
      field('name', $._member_name),
      ':',
      $.type_expression,
      optional($.collection_options),
      optional('?'),
      optional($.reference_by_clause),
      optional($._annotations),
      optional(seq('=', field('value', $.value))),
      $._member_end,
    ),

    type_expression: $ => choice(
      seq($.primitive_type, optional($.type_size)),
      seq($.type_identifier, optional($.generic_arguments)),
      $.inline_record,
    ),

    // A 'record' is written where it is the item of a collection with a table, which no migration declares apart (048).
    inline_record: $ => seq('record', '{', repeat($.member_declaration), '}'),

    // The clock (105), the one function whose result the rows that are there take.
    builtin_call: $ => seq(optional(seq('std', '.')), 'now', '(', ')'),

    // What the rows that are there take.
    value: $ => choice(
      $.string_literal,
      seq(optional('-'), $.number_literal),
      $.boolean_literal,
      $.builtin_call,
      'todo',
    ),
  },
});
