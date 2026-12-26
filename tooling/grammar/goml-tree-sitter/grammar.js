// Tree-sitter grammar for the Goodb Migration Language (.goml, Feature 031). It extends the grammar of schemas, so that
// members, types, annotations, values and expressions are read as they are there, and adds the statements of a
// migration. A grammar of its own keeps the words of migrations from being keywords in a .goql file. It follows the
// parser of the compiler (MigrationParser), which is what decides.
const goodbql = require('../goodbql-tree-sitter/grammar.js');

// What stands between 'sql' and the '{' of a block, as SqlBlockHeader of the compiler reads it. 'sql', 'sql(postgres)' and
// the rest are what is meant; any run of '(', ',' and names of databases opens a body too, so that one with a parenthesis
// left out is still read as SQL, and the compiler reports it. A ')' only closes the '(' that follows 'sql'.
// The databases named so far say by whose rules the body ends: by state, the external token of the body and the state
// after one more name.
const NAMED = {
  none: { body: '_sql_body', postgres: 'postgres', sqlite: 'sqlite' },
  postgres: { body: '_sql_body_postgres', postgres: 'postgres', sqlite: 'both' },
  sqlite: { body: '_sql_body_sqlite', postgres: 'both', sqlite: 'sqlite' },
  both: { body: '_sql_body', postgres: 'both', sqlite: 'both' },
};

const block = ($, named) => [
  '{',
  optional(field('body', alias($[NAMED[named].body], $.sql_body))),
  '}',
  optional(';'),
];

// One more name of a database, and the state it leads to.
const names = ($, named, suffix) => ['postgres', 'sqlite']
  .map(name => seq(alias(name, $.dialect), $[`_sql_${NAMED[named][name]}${suffix}`]));

// '_sql_x_open' is after 'sql(', where a ')' may still close the list; '_sql_x' is where none may.
const headerRules = () => Object.fromEntries(Object.keys(NAMED).flatMap(named => [
  [`_sql_${named}_open`, $ => choice(
    seq(optional(')'), ...block($, named)),
    seq(',', $[`_sql_${named}_open`]),
    seq('(', $[`_sql_${named}`]),
    ...names($, named, '_open'),
  )],
  [`_sql_${named}`, $ => choice(
    seq(...block($, named)),
    seq(choice('(', ','), $[`_sql_${named}`]),
    ...names($, named, ''),
  )],
]));

module.exports = grammar(goodbql, {
  name: 'goml',

  // The body of a 'sql' block, up to the '}' that closes it (src/scanner.c). The last one is used by no rule: it is
  // valid only while tree-sitter recovers from an error, which is how the scanner knows to stay out of it.
  externals: $ => [
    $._sql_body,
    $._sql_body_postgres,
    $._sql_body_sqlite,
    // Nothing, in front of a 'sql' block whose statement or change before it lacks its ';'.
    $._missing_semicolon,
    $._error_sentinel,
  ],

  // The conflict of the base grammar is between rules that no migration reaches.
  conflicts: _ => [],

  rules: {
    // A query in parentheses is only written in a 'query' (026), which no migration has.
    expression: ($, previous) => choice(
      ...previous.members.filter(member => member.name !== 'subquery_expression'),
    ),

    // The ';' that ends a statement or a change. The compiler goes on without it where a 'sql' block follows, and so
    // does the highlighting: the body would otherwise be read as GoodbQL. Only there: a block written where no
    // statement can stand, as inside the braces of an entity, is an error whose body is not read as SQL.
    _end: $ => choice(';', $._missing_semicolon),

    source_file: $ => seq(
      optional($.without_transaction),
      repeat($._statement),
    ),

    without_transaction: $ => seq('without', 'transaction', $._end),

    _statement: $ => choice(
      $._structural_statement,
      $.module_declaration,
      $.declare_statement,
      $.sql_block,
      $.todo_statement,
    ),

    // What 'declare' may hold.
    _structural_statement: $ => choice(
      $.create_module,
      $.create_entity,
      $.alter_module,
      $.alter_entity,
      $.rename_module,
      $.rename_entity,
      $.disposal_statement,
    ),

    // `module x;`, the scope of the names that follow.
    module_declaration: $ => seq('module', field('name', $.identifier), $._end),

    create_module: $ => seq(
      'create', 'module', field('name', $.identifier), optional($._annotations), $._end,
    ),

    create_entity: $ => seq(
      'create',
      optional($._annotations),
      'entity',
      $.entity_name,
      '{',
      repeat($.member_declaration),
      '}',
      optional(';'),
    ),

    alter_module: $ => seq(
      'alter',
      'module',
      field('name', $.identifier),
      optional($._annotations),
      choice(
        $._end,
        seq('{', 'remove', $.annotation, $._end, '}', optional(';')),
      ),
    ),

    alter_entity: $ => seq(
      'alter',
      optional($._annotations),
      'entity',
      $.entity_name,
      choice(
        $._end,
        seq('{', repeat($._change), '}', optional(';')),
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
      ),
      $._end,
    ),

    declare_statement: $ => seq(
      'declare',
      '{',
      repeat($._structural_statement),
      '}',
      $.run_block,
      optional(';'),
    ),

    run_block: $ => seq('run', '{', repeat(choice($.sql_block, $.todo_statement)), '}'),

    todo_statement: $ => seq('todo', $._end),

    // `sql { … }`, `sql(postgres) { … }` and `sql(sqlite) { … }`.
    sql_block: $ => seq('sql', choice(
      seq(...block($, 'none')),
      seq('(', $._sql_none_open),
      seq(',', $._sql_none),
      ...names($, 'none', ''),
    )),

    ...headerRules(),

    // Name := [ module "." ] identifier
    entity_name: $ => seq(
      optional(seq(field('module', $.identifier), '.')),
      field('name', $.identifier),
    ),

    // --- The changes of 'alter entity' ------------------------------------

    _change: $ => choice(
      $.add_change,
      $.alter_change,
      $.restore_change,
      $.rename_change,
      $.ending_change,
      $.remove_change,
    ),

    add_change: $ => seq('add', choice($.member_declaration, seq($.annotation, $._end))),
    alter_change: $ => seq('alter', $.member_declaration),
    restore_change: $ => seq('restore', $.member_declaration),
    rename_change: $ => seq(
      'rename', field('name', $.identifier), 'to', field('new_name', $.identifier), $._end,
    ),
    ending_change: $ => seq(choice('keep', 'drop'), field('name', $.identifier), $._end),
    remove_change: $ => seq(
      'remove',
      choice($.annotation, seq('constraint', $.string_literal)),
      $._end,
    ),

    // `name: Type[?] {@annotation} [= value];`. A collection of values is a column (037); one of entities has none,
    // and is not written.
    member_declaration: $ => seq(
      field('name', $.identifier),
      ':',
      $.type_expression,
      optional('?'),
      optional($._annotations),
      optional(seq('=', field('value', $.value))),
      $._end,
    ),

    type_expression: $ => choice(
      $.primitive_type,
      seq($.type_identifier, optional($.generic_arguments)),
    ),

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
