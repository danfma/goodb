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
      $.skip_clause,
      $.take_clause,
      $.with_clause,
      $.let_clause,
      $.join_clause,
    ),

    // `let name = value` and `[left] join alias in Entity on condition` (026).
    let_clause: $ => seq('let', field('name', $.identifier), '=', $.expression),
    join_clause: $ => seq(
      optional('left'), 'join', $.identifier, 'in', $.identifier, 'on', $.expression,
    ),

    mutation_statement: $ => choice(
      $.insert_statement,
      $.update_statement,
      $.delete_statement,
      $.with_clause,
      $.returning_clause,
    ),

    // `from alias in Source` (016); in parentheses the source may be a collection, `c.orders` (026).
    from_clause: $ => seq('from', $.identifier, 'in', $.qualified_identifier),

    // `where <condition> [when a && b]` (016).
    where_clause: $ => seq('where', $.expression, optional($.when_clause)),
    when_clause: $ => seq(
      'when',
      $.identifier,
      repeat(seq('&&', $.identifier)),
    ),

    skip_clause: $ => seq('skip', $.page_bound, optional($.when_clause)),
    take_clause: $ => seq('take', $.page_bound, optional($.when_clause)),
    page_bound: $ => choice($.number_literal, $.identifier),

    // `select w` (full entity), `select a { … }` (root-object shape, 009 US1),
    // `select { … }` (free composition, 009 US2), with an optional `into` target (009 US3).
    select_clause: $ => seq(
      'select',
      optional('distinct'),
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
    order_term: $ => seq($.expression, optional(choice('ascending', 'descending'))),

    insert_statement: $ => seq(
      'insert',
      $.identifier,
      optional($.identifier),
      '{',
      repeat($.assignment),
      '}',
      optional($.conflict_clause),
    ),

    // `on conflict (<members>) update { … } | ignore` (023).
    conflict_clause: $ => seq(
      'on', 'conflict',
      '(',
      seq($.expression, repeat(seq(',', $.expression))),
      ')',
      choice('ignore', seq('update', '{', repeat($.assignment), '}')),
    ),

    update_statement: $ => seq(
      'update',
      $.identifier,
      optional($.identifier),
      repeat($.where_clause),
      'set',
      '{',
      repeat($.assignment),
      '}',
    ),

    delete_statement: $ => seq(
      'delete',
      $.identifier,
      optional($.identifier),
      repeat($.where_clause),
    ),

    with_clause: $ => seq(
      'with',
      $.identifier,
      '=',
      '(',
      choice($.insert_statement, $.update_statement, $.delete_statement, $.expression),
      optional($.returning_clause),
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
      choice('=', '+=', '-='),
      $.expression,
    ),

    // --- Expressions ------------------------------------------------------
    // From the loosest: ?: , ??, ||, &&, comparison, + -, * / %, unary, postfix (025).

    expression: $ => choice(
      $.member_expression,
      $.identifier,
      $.string_literal,
      $.number_literal,
      $.boolean_literal,
      $.parenthesized_expression,
      $.conditional_expression,
      $.binary_expression,
      $.not_expression,
      $.negation_expression,
      $.call_expression,
      $.null_test,
      $.membership_expression,
      $.subquery_expression,
      $.lambda_expression,
    ),

    // A query in parentheses, and the argument of a method of a collection (026).
    subquery_expression: $ => seq('(', repeat1($.query_statement), ')'),
    lambda_expression: $ => prec.right(1, seq(
      field('parameter', $.identifier), '=>', $.expression,
    )),

    parenthesized_expression: $ => seq('(', $.expression, ')'),

    conditional_expression: $ => prec.right(1, seq(
      $.expression, '?', $.expression, ':', $.expression,
    )),

    binary_expression: $ => {
      const levels = [
        [prec.right, 2, '??'],
        [prec.left, 3, '||'],
        [prec.left, 4, '&&'],
        [prec.left, 5, choice('==', '!=', '<=', '>=', '<', '>', 'like')],
        [prec.left, 6, choice('+', '-')],
        [prec.left, 7, choice('*', '/', '%')],
      ];

      return choice(...levels.map(([associate, level, operator]) => associate(level, seq(
        $.expression,
        alias(operator, $.binary_operator),
        $.expression,
      ))));
    },

    not_expression: $ => prec(8, seq('!', $.expression)),
    negation_expression: $ => prec(8, seq('-', $.expression)),
    null_test: $ => prec.left(5, seq($.expression, 'is', optional('not'), 'null')),
    membership_expression: $ => prec.left(5, seq(
      $.expression,
      optional('not'),
      'in',
      choice($.list_literal, $.identifier),
    )),
    list_literal: $ => seq('[', optional(seq($.expression, repeat(seq(',', $.expression)))), ']'),

    member_expression: $ => prec.left(9, seq($.expression, choice('.', '?.'), $.identifier)),
    call_expression: $ => prec(10, seq(
      field('function', $.member_expression),
      '(',
      optional(seq($.expression, repeat(seq(',', $.expression)))),
      ')',
    )),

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
