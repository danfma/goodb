// Tree-sitter grammar for GoodbQL (Feature 011) — canonical source of truth.
// Designed for syntax highlighting: it favors recognizing the FR-003 semantic categories
// (keywords, types/entity names, comments, strings, numbers, params, aliases, punctuation)
// over full semantic validation. `word` makes DSL keywords reserved so they highlight
// distinctly from identifiers.
module.exports = grammar({
  name: 'goodbql',

  word: $ => $.identifier,

  extras: $ => [
    /\s+/,
    $.comment,
  ],

  rules: {
    source_file: $ => repeat(choice(
      $.module_declaration,
      $.scalar_definition,
      $.entity_definition,
      $.query_definition,
      $.mutation_definition,
      $.group_definition,
    )),

    // `@schema("public") module sales;`
    module_declaration: $ => seq(optional($._annotations), 'module', $.identifier, ';'),

    // --- Annotations (028) ------------------------------------------------

    // `@name` or `@name(arguments)`, in front of what it describes.
    _annotations: $ => repeat1($.annotation),

    annotation: $ => seq(
      '@',
      field('name', $.identifier),
      optional($.argument_list),
    ),

    argument_list: $ => seq(
      '(',
      optional(seq($.argument, repeat(seq(',', $.argument)))),
      ')',
    ),

    // Positional or named (`name: "…"`); the expression of `@check` is a (binary) expression.
    argument: $ => choice(
      seq(field('name', $.identifier), ':', $.string_literal),
      $.expression,
    ),

    // --- Schema (.goql) ---------------------------------------------------

    // Custom scalar type (012 US4): `scalar Name extending Base;`.
    scalar_definition: $ => seq(
      optional($._annotations),
      'scalar',
      field('name', $.identifier),
      'extending',
      choice($.primitive_type, $.type_identifier),
      ';',
    ),

    // `[abstract] entity Name [extending A, B] { … }` (012 US5).
    entity_definition: $ => seq(
      optional($._annotations),
      optional('abstract'),
      'entity',
      $.identifier,
      optional($.extends_clause),
      '{',
      repeat($.member_declaration),
      '}',
    ),

    extends_clause: $ => seq('extending', $.identifier, repeat(seq(',', $.identifier))),

    // `name: TypeExpr[?];`
    member_declaration: $ => seq(
      optional($._annotations),
      field('name', $.identifier),
      ':',
      $.type_expression,
      optional('?'),
      ';',
    ),

    type_expression: $ => choice(
      $.primitive_type,
      seq($.type_identifier, optional($.generic_arguments)),
    ),

    type_identifier: $ => $.identifier,

    // 012: PascalCase value-type vocabulary.
    primitive_type: $ => choice(
      'String', 'Char', 'Byte', 'Short', 'Int', 'Long', 'Float', 'Double',
      'Decimal', 'Bool', 'Uuid', 'DateTime', 'LocalDateTime', 'Date', 'Time', 'Json', 'JsonText',
    ),

    generic_arguments: $ => seq(
      '<',
      $.type_expression,
      repeat(seq(',', $.type_expression)),
      '>',
    ),

    // --- Operations (.goql) ------------------------------------------------

    // `group name { … }` (022): units reached as `session.Name`. One level only.
    group_definition: $ => seq(
      'group',
      field('name', $.identifier),
      '{',
      repeat(choice($.query_definition, $.mutation_definition)),
      '}',
    ),

    query_definition: $ => seq(
      'query',
      $.identifier,
      optional($.parameter_list),
      '{',
      repeat($.query_statement),
      '}',
    ),

    mutation_definition: $ => seq(
      'mutation',
      $.identifier,
      optional($.parameter_list),
      '{',
      repeat($.mutation_statement),
      '}',
    ),

    parameter_list: $ => seq(
      '(',
      optional(seq($.parameter, repeat(seq(',', $.parameter)))),
      ')',
    ),

    parameter: $ => seq(
      field('name', $.identifier),
      ':',
      optional('optional'),
      $.type_expression,
    ),

    query_statement: $ => choice(
      $.from_clause,
      $.where_clause,
      $.select_clause,
      $.order_by_clause,
      $.with_clause,
    ),

    mutation_statement: $ => choice(
      $.insert_statement,
      $.update_statement,
      $.delete_statement,
      $.with_clause,
      $.returning_clause,
    ),

    from_clause: $ => seq('from', $.identifier, optional($.identifier)),
    where_clause: $ => seq('where', $.expression),

    // `select w` (full entity), `select a { … }` (root-object shape, 009 US1),
    // `select { … }` (free composition, 009 US2), with an optional `into` target (009 US3).
    select_clause: $ => seq(
      'select',
      choice(
        $.shape_expression,
        seq($.expression, optional($.shape_expression)),
      ),
      optional($.into_clause),
    ),

    into_clause: $ => seq('into', $.qualified_identifier),
    qualified_identifier: $ => seq($.identifier, repeat(seq('.', $.identifier))),

    order_by_clause: $ => seq(
      'order', 'by',
      $.order_term,
      repeat(seq(',', $.order_term)),
    ),
    order_term: $ => seq($.expression, optional(choice('asc', 'desc'))),

    insert_statement: $ => seq(
      'insert',
      $.identifier,
      optional($.identifier),
      '{',
      repeat($.assignment),
      '}',
    ),

    update_statement: $ => seq(
      'update',
      $.identifier,
      optional($.identifier),
      optional($.where_clause),
      'set',
      '{',
      repeat($.assignment),
      '}',
    ),

    delete_statement: $ => seq(
      'delete',
      $.identifier,
      optional($.identifier),
      optional($.where_clause),
    ),

    with_clause: $ => seq(
      'with',
      $.identifier,
      '=',
      '(',
      choice($.insert_statement, $.update_statement, $.delete_statement, $.expression),
      ')',
    ),

    returning_clause: $ => seq('returning', choice($.shape_expression, $.expression)),

    // Fields may be separated by commas (009 shapes) or just whitespace (terse projections);
    // a trailing comma is tolerated.
    shape_expression: $ => seq('{', repeat(seq($.shape_field, optional(','))), '}'),
    shape_field: $ => choice(
      seq(field('name', $.identifier), '=', $.expression),        // free composition: x = path
      seq(field('name', $.identifier), ':', $.shape_expression),  // nested shape: writer: { … }
      $.expression,                                               // bare column or path: title / u.id
    ),

    assignment: $ => seq(
      choice($.member_expression, $.identifier),
      '=',
      $.expression,
    ),

    // --- Expressions ------------------------------------------------------

    expression: $ => choice(
      $.member_expression,
      $.identifier,
      $.string_literal,
      $.number_literal,
      $.boolean_literal,
      $.parenthesized_expression,
      $.binary_expression,
    ),

    parenthesized_expression: $ => seq('(', $.expression, ')'),

    binary_expression: $ => prec.left(1, seq($.expression, $.binary_operator, $.expression)),

    member_expression: $ => prec.left(2, seq($.expression, '.', $.identifier)),

    binary_operator: $ => choice('==', '!=', '<=', '>=', '<', '>', '&&', '||'),

    // --- Tokens -----------------------------------------------------------

    identifier: $ => /[a-zA-Z_][a-zA-Z0-9_]*/,

    string_literal: $ => token(seq('"', repeat(choice(/[^"\\]/, /\\./)), '"')),
    number_literal: $ => /\d+(\.\d+)?/,
    boolean_literal: $ => choice('true', 'false'),

    comment: $ => token(choice(
      seq('#', /.*/),
      seq('//', /.*/),
      seq('/*', /[^*]*\*+([^\/*][^*]*\*+)*/, '/'),
    )),
  },
});
