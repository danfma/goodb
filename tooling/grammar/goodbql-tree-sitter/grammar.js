// Tree-sitter grammar for GoodbQL (Feature 011) — canonical source of truth.
// Designed for syntax highlighting: it favors recognizing the FR-003 semantic categories
// (keywords, types/entity names, comments, strings, numbers, params, aliases, punctuation)
// over full semantic validation. `word` makes DSL keywords reserved so they highlight
// distinctly from identifiers.
module.exports = grammar({
  name: 'goodbql',

  word: $ => $.identifier,

  // External scanner (src/scanner.c): zero-width line-end tokens and top-level same-line annotations (090).
  externals: $ => [
    $._line_end,
    $._member_line_end,
    $._command_end,
    $._same_line,
    $._error_sentinel,
  ],

  // A name at the start of an assignment is its target or the word in front of it: what follows says which.
  conflicts: $ => [
    [$.assignment, $.expression],
    // `(` after a type starts its size or the options of a collection, which the next token tells.
    [$.type_expression],
  ],

  // '\s' does not have the line ends of C# beyond ASCII, which the compiler reads as blanks.
  extras: $ => [
    /[\s\u0085\u2028\u2029]+/,
    $.comment,
  ],

  rules: {
    source_file: $ => repeat(choice(
      $.module_declaration,
      $.session_definition,
      $.alias_definition,
      $.scalar_definition,
      $.trait_definition,
      $.record_definition,
      $.entity_definition,
      $.view_definition,
      $.external_view_definition,
      $.query_definition,
      $.mutation_definition,
      $.group_definition,
      $.function_definition,
      $.extension_definition,
      $.type_extension_definition,
    )),

    // An item ends with ';', a new line, before '}', or at EOF (090).
    _item_end: $ => choice(';', $._line_end),
    _member_end: $ => choice(';', $._member_line_end),
    _command_item_end: $ => choice(';', $._command_end),

    // An extension of PostgreSQL (043): `postgres::extension unaccent @schema("public")`. The word is not reserved.
    extension_definition: $ => seq($.extension_name, optional($._inline_annotations), $._item_end),

    extension_name: $ => seq(
      field('database', alias($.identifier, $.dialect)),
      '::',
      'extension',
      field('name', choice($.identifier, $.string_literal)),
    ),

    // `module sales @schema("public")`
    module_declaration: $ => seq('module', $.identifier, optional($._inline_annotations), $._item_end),

    // A value that a session holds: `session tenant_id: Uuid @setting("app.tenant")` (041). A '?' is read, and
    // refused by the compiler.
    session_definition: $ => seq(
      'session',
      field('name', $.identifier),
      ':',
      $.type_expression,
      optional('?'),
      optional($._inline_annotations),
      $._item_end,
    ),


    // --- Annotations (028) ------------------------------------------------

    // `@name` or `@name(arguments)`. What declares one thing in a line takes its annotations after its type or name; an
    // entity and a trait take them in front (038). Outside an entity, annotations stay on the declaration's line (090).
    _annotations: $ => repeat1($.annotation),
    _inline_annotations: $ => repeat1(seq($._same_line, $.annotation)),

    // The name, or the database before it, is glued to its '@', as the compiler reads it. An '@' alone is read too, so
    // that one that is still being written does not take the next member with it: an annotation follows a type, and that
    // member is on the next line.
    //
    // `@database::name` is read with any word before the '::'; the compiler says which databases and annotations there are.
    annotation: $ => seq(
      '@',
      optional(seq(
        choice(
          field('name', alias(token.immediate(/[a-zA-Z_][a-zA-Z0-9_]*/), $.identifier)),
          seq(
            alias(token.immediate(/[a-zA-Z_][a-zA-Z0-9_]*/), $.dialect),
            '::',
            field('name', $.identifier),
          ),
        ),
        optional($.argument_list),
      )),
    ),

    argument_list: $ => seq(
      '(',
      optional(seq($.argument, repeat(seq(',', $.argument)))),
      ')',
    ),

    // Positional or named (`name: "…"`, `force: true`); the expression of `@check` is a (binary) expression. The `to:`
    // of a policy takes several roles in parentheses (065). `@index` (063) orders a member, takes its condition after
    // `where:`, and its other columns in `include: a` or `include: (a, b)`, as the `per:` of a rule against overlap (108).
    // `@when_deleted` (084) takes `delete` or `null`.
    argument: $ => choice(
      seq(field('name', $.identifier), ':', choice(
        $.string_literal,
        $.string_list,
        $.boolean_literal,
        $.identifier,
        seq('(', $.identifier, repeat(seq(',', $.identifier)), ')'),
      )),
      seq('where', ':', $.expression),
      seq('include', ':', choice(
        $.identifier,
        seq('(', $.identifier, repeat(seq(',', $.identifier)), ')'),
      )),
      seq($.expression, optional(choice('asc', 'desc'))),
      'delete',
      $.null_literal,
    ),

    string_list: $ => seq('(', $.string_literal, repeat(seq(',', $.string_literal)), optional(','), ')'),

    // --- Schema (.goql) ---------------------------------------------------

    // Another name for a type, a collection included (035). An annotation of one is read, and refused by the
    // compiler.
    alias_definition: $ => seq(
      'alias',
      field('name', $.identifier),
      '=',
      $.type_expression,
      optional($._inline_annotations),
      $._item_end,
    ),

    // Members that entities reuse (035).
    trait_definition: $ => seq(
      optional($._annotations),
      'trait',
      field('name', $.identifier),
      optional($.extends_clause),
      '{',
      repeat($.member_declaration),
      optional($.rules_block),
      '}',
    ),

    // A type with members and no table: a parameter of a mutation (055), an item of a collection with a table (048).
    record_definition: $ => seq(
      optional($._annotations),
      'record',
      field('name', $.identifier),
      optional($.extends_clause),
      '{',
      repeat($.member_declaration),
      '}',
    ),

    // Custom scalar type (012 US4): `scalar Name extending Base @annotation`.
    scalar_definition: $ => seq(
      'scalar',
      field('name', $.identifier),
      'extending',
      choice(seq($.primitive_type, optional($.type_size)), $.type_identifier),
      optional($._inline_annotations),
      $._item_end,
    ),

    // `[abstract | external] entity Name [extending A, B] { … }` (012 US5, 049, 085).
    entity_definition: $ => seq(
      optional($._annotations),
      optional(choice('abstract', 'external')),
      'entity',
      $.identifier,
      optional($.extends_clause),
      '{',
      repeat($.member_declaration),
      optional($.rules_block),
      '}',
    ),

    // Entity-level rules at the end of an entity or trait body (085): `rules { unique(a, b) … }`.
    rules_block: $ => seq(
      'rules',
      '{',
      repeat($.rule_declaration),
      '}',
    ),

    // Unprefixed rule declaration: `unique(a, b)`, `postgres::policy(…)`.
    rule_declaration: $ => seq(
      choice(
        field('name', $.identifier),
        seq(
          alias($.identifier, $.dialect),
          '::',
          field('name', $.identifier),
        ),
      ),
      optional($.argument_list),
      $._item_end,
    ),

    extends_clause: $ => seq('extending', $._type_name, repeat(seq(',', $._type_name))),

    // A name of a type or of an entity, with the module where the name alone does not say which (049).
    // After 'as' a '.' goes on with the name, and is no member of the value (092).
    _type_name: $ => prec.right(seq(optional(seq(field('module', $.identifier), '.')), $.identifier)),

    // `name: TypeExpr[?] [by (…)] @annotation`. `rules`, `by`, `with` stay free as member names (085, 086).
    member_declaration: $ => seq(
      field('name', $._member_name),
      ':',
      $.type_expression,
      optional($.collection_options),
      optional('?'),
      optional($.reference_by_clause),
      optional($._annotations),
      $._member_end,
    ),

    // A key that a reference refers to (086): `by (tenant_id shared, code)`, `by (tenant_id shared with org_id, id)`.
    // `shared` is read as a name so that members and variables called `shared` stay free; the highlight query tells it
    // apart.
    reference_by_clause: $ => seq(
      'by',
      '(',
      optional(seq($.reference_by_part, repeat(seq(',', $.reference_by_part)))),
      ')',
    ),

    reference_by_part: $ => seq(
      field('part', $.reference_by_name),
      optional(seq(
        field('shared', $.identifier),
        optional(seq('with', field('holder', $._member_name))),
      )),
    ),

    reference_by_name: $ => seq(
      field('member', $._member_name),
      optional(seq('.', field('subpart', $._member_name))),
    ),

    _member_name: $ => choice(
      $.identifier,
      alias('rules', $.identifier),
      alias('by', $.identifier),
      alias('with', $.identifier),
    ),

    // The options of a collection, in parentheses after its type (034): `(order: [a desc, b])`, `(key: code)`,
    // `(index: position, start: 1)`.
    // Their names are read as names, so that a member may be called `order`, `key` or `owner`.
    collection_options: $ => seq(
      '(',
      $.collection_option,
      repeat(seq(',', $.collection_option)),
      ')',
    ),

    collection_option: $ => seq(
      field('name', $.identifier),
      ':',
      choice(
        $.option_member,
        $.option_number,
        // The name of a table or of a column of a collection with a table of its own (048).
        $.string_literal,
        seq('[', $.option_member, repeat(seq(',', $.option_member)), ']'),
      ),
    ),

    // The whole constant of `start:`.
    option_number: $ => seq(optional('-'), $.number_literal),

    option_member: $ => seq(
      // `from:` names an entity, which may be of another module.
      optional(seq(field('module', $.identifier), '.')),
      field('member', $.identifier),
      optional('desc'),
    ),

    // The size of a `String` or of a `Decimal`: `String(120)`, `Decimal(18, 2)` (079).
    type_size: $ => seq('(', $.number_literal, repeat(seq(',', $.number_literal)), ')'),

    type_expression: $ => choice(
      seq($.primitive_type, optional($.type_size)),
      seq($.type_identifier, optional($.generic_arguments)),
    ),

    type_identifier: $ => $._type_name,

    // 012: PascalCase value-type vocabulary.
    primitive_type: $ => choice(
      'String', 'Char', 'Byte', 'Short', 'Int', 'Long', 'Float', 'Double',
      'Decimal', 'Bool', 'Uuid', 'DateTime', 'LocalDateTime', 'Date', 'Time', 'Json', 'JsonText',
      'Bytes',
    ),

    generic_arguments: $ => seq(
      '<',
      $.type_expression,
      repeat(seq(',', $.type_expression)),
      '>',
    ),

    // A function of the database (042): `function name(value: String?): String? = "schema.name"`, or one name for each
    // database, `postgres::"…", sqlite::"…"`. A parameter and the result take `@postgres::column_type("…")` (062). One with
    // a body in place of the name is written in GoodbQL (103), and its result may have no type. Without a type before '='
    // it gives nothing (110).
    // `@pure` stands before the word (111).
    function_definition: $ => seq(
      optional($._annotations),
      'function',
      field('name', $.identifier),
      '(',
      optional(seq($.function_parameter, repeat(seq(',', $.function_parameter)))),
      ')',
      choice(
        seq(
          optional($._function_result),
          '=',
          $.function_target,
          repeat(seq(',', $.function_target)),
          $._item_end,
        ),
        seq(optional($._function_result), $.function_body, optional(';')),
      ),
    ),

    _function_result: $ => seq(
      ':',
      $.type_expression,
      optional('?'),
      optional($._inline_annotations),
    ),

    // What a function that is written in GoodbQL gives (103): any number of `let`, and one expression.
    function_body: $ => seq(
      '{', repeat(seq($.let_clause, optional(';'))), $.expression, optional(';'), '}',
    ),

    // The members that a module computes of a type (106): `extension Date { quarter: Int { (this.month + 2) / 3 } }`. The
    // word is not reserved, and neither is `this`.
    type_extension_definition: $ => seq(
      'extension',
      field('type', choice($.primitive_type, $.type_identifier)),
      '{',
      repeat($.computed_member),
      '}',
    ),

    computed_member: $ => seq(
      field('name', $.identifier),
      optional(seq(':', $.type_expression, optional('?'))),
      // `@stored`, of one that the database keeps (116).
      optional($._annotations),
      $.function_body,
      optional(';'),
    ),

    function_parameter: $ => seq(
      field('name', $.identifier),
      ':',
      $.type_expression,
      optional('?'),
      optional($._annotations),
    ),

    function_target: $ => seq(
      optional(seq(field('database', $.identifier), '::')),
      field('name', $.string_literal),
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
      optional('stream'),
      'query',
      $.identifier,
      optional($.parameter_list),
      '{',
      repeat($.query_statement),
      '}',
    ),

    // A query that the database keeps, which is read as an entity is (099): `view Name { from … select { … } }`, and after
    // the query the rules of a `@materialized` one.
    view_definition: $ => seq(
      optional($._annotations),
      'view',
      field('name', $.identifier),
      '{',
      repeat($.query_statement),
      optional($.rules_block),
      '}',
    ),

    // A view that something else makes, which declares its members as an entity does (099).
    external_view_definition: $ => seq(
      optional($._annotations),
      'external',
      'view',
      field('name', $.identifier),
      '{',
      repeat($.member_declaration),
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
      $.type_expression,
      // The value may be missing, as a member is written (052).
      optional('?'),
      optional($.reference_by_clause),
      // What it is when the caller leaves it out (100).
      optional(seq('=', field('default', $._parameter_default))),
    ),

    _parameter_default: $ => choice(
      $.string_literal,
      $.boolean_literal,
      $.null_literal,
      seq(optional('-'), $.number_literal),
    ),

    // A ';' may follow any clause of a query, and more than one is read as one (090).
    query_statement: $ => seq(
      choice(
        $.from_clause,
        seq($.where_clause, repeat($.or_where_clause)),
        $.select_clause,
        $.order_by_clause,
        $.skip_clause,
        $.take_clause,
        $.pick_clause,
        $.lock_clause,
        $.with_clause,
        $.let_clause,
        $.join_clause,
        $.group_clause,
        $.also_clause,
      ),
      repeat(';'),
    ),

    // `also` and what the next query starts with (128). In parentheses a query may be the name that a `let` gave it; the
    // build refuses one in a body, which is not told here. The word is not reserved.
    also_clause: $ => seq('also', choice($.from_clause, $.let_clause, $.identifier)),

    // `let name = value`, `[left] join alias in Entity on condition` (026, 090) or `… in row.reference` (120), whose
    // `on` may be left out, and `group <rows> by <key>, … into <alias>`
    // (087). A clause may follow a `let` on its line; the build refuses another `let` there without a ';', which is not
    // told here.
    let_clause: $ => seq('let', field('name', $.identifier), '=', $.expression),
    join_clause: $ => seq(
      optional('left'), 'join', $.identifier, 'in', $.qualified_identifier, optional(seq('on', $.expression)),
    ),
    group_clause: $ => seq(
      'group',
      field('rows', choice($.shape_expression, $.identifier)),
      'by',
      $.group_key,
      repeat(seq(',', $.group_key)),
      'into',
      field('alias', $.identifier),
    ),
    group_key: $ => choice(
      seq(field('name', $._field_name), '=', $.expression),
      $.expression,
    ),

    // More than one ';' after a command is read as one, as after a clause of a query (090).
    mutation_statement: $ => seq(
      choice(
        seq(
          choice(
            $.insert_statement,
            $.update_statement,
            $.delete_statement,
            $.refresh_statement,
            $.call_statement,
            $.returning_clause,
          ),
          $._command_item_end,
        ),
        seq(
          choice(alias($.binding_of_commands, $.with_clause), $.order_by_clause, $.atomic_block),
          $._item_end,
        ),
      ),
      repeat(';'),
    ),

    // `atomic { … }` and `atomic(mode: "…") { … }`: commands that are all or nothing (070). A word of its own only here.
    atomic_block: $ => seq(
      'atomic',
      optional(seq('(', field('option', 'mode'), ':', $.string_literal, ')')),
      '{',
      repeat($.mutation_statement),
      '}',
    ),

    // A `with` of a mutation, which may also bind what a block gives (070).
    binding_of_commands: $ => seq(
      'with',
      $.identifier,
      '=',
      choice($._bound_command, $.atomic_block),
    ),

    // `from alias in Source` (016); in parentheses the source may be a collection, `c.orders` (026).
    // Or it is a query in parentheses, which may be a list of them (098, 128).
    from_clause: $ => seq('from', $.identifier, 'in', $._query_source),
    _query_source: $ => choice(alias($.source_path, $.qualified_identifier), $.subquery_expression),
    source_path: $ => seq($.identifier, repeat(seq(choice('.', '?.'), $.identifier))),

    // `where <condition> [when a && b]` (016).
    where_clause: $ => seq('where', $.expression, optional($.when_clause)),
    // `or where <condition> [when a]`: one more way for a row to be in the result (102). Only after a `where` of a query.
    or_where_clause: $ => seq('or', 'where', $.expression, optional($.when_clause)),
    when_clause: $ => seq(
      'when',
      $.identifier,
      repeat(seq('&&', $.identifier)),
    ),

    skip_clause: $ => seq('skip', $.page_bound, optional($.when_clause)),
    take_clause: $ => seq('take', $.page_bound, optional($.when_clause)),
    // `pick <n> per <key>, …`: the first rows of each key (094).
    pick_clause: $ => seq(
      'pick', $.page_bound, 'per', $.expression, repeat(seq(',', $.expression)),
    ),
    page_bound: $ => choice($.number_literal, $.identifier),

    // `lock j.owner to keep [skip locked | nowait]`: one row, and what it is locked for (121).
    lock_clause: $ => prec.right(seq(
      'lock',
      alias($.locked_row, $.qualified_identifier),
      'to',
      choice('delete', 'update', 'read', 'keep'),
      optional(choice(seq('skip', 'locked'), 'nowait')),
    )),
    locked_row: $ => seq($.identifier, repeat(seq('.', $.identifier))),

    // `select w` (full entity), `select a { … }` (root-object shape, 009 US1),
    // `select { … }` (free composition, 009 US2), with an optional `into` target (009 US3).
    // `select one …` gives one row at most (114).
    select_clause: $ => seq(
      'select',
      optional('distinct'),
      choice(
        seq(
          optional('one'),
          choice(
            $.shape_expression,
            seq($.expression, optional($.shape_expression)),
          ),
        ),
        $._value_named_one,
      ),
      optional($.into_clause),
    ),

    // `one` is a word only before what it takes: a row, a `let` or a parameter may have the name.
    _value_named_one: $ => choice(
      alias($._one_as_a_name, $.expression),
      alias($._value_of_a_row_named_one, $.expression),
    ),
    _one_as_a_name: $ => alias('one', $.identifier),
    _value_of_a_row_named_one: $ => alias($._member_of_one, $.member_expression),
    _member_of_one: $ => seq(alias($._one_as_a_name, $.expression), '.', $.identifier),

    into_clause: $ => seq('into', $.qualified_identifier),
    qualified_identifier: $ => seq($.identifier, repeat(seq('.', $.identifier))),
    // At least two names, taken whole before the 'in' in front of them ends.
    _member_path: $ => prec.left(12, seq($.identifier, repeat1(seq('.', $.identifier)))),

    order_by_clause: $ => seq(
      'order', 'by',
      $.order_term,
      repeat(seq(',', $.order_term)),
    ),
    order_term: $ => seq($.expression, optional(choice('ascending', 'descending'))),

    insert_statement: $ => seq(
      'insert',
      $._type_name,
      $.identifier,
      optional($.row_source),
      optional($.matched_by_clause),
      '{',
      repeat(seq($.assignment, $._item_end)),
      '}',
      optional($.else_clause),
    ),

    // `from item in list`: a row for each item of a list of records (055).
    row_source: $ => seq('from', field('item', $.identifier), 'in', field('list', $.identifier)),

    // `matched by member, … [where condition]` before an insert block (083).
    matched_by_clause: $ => seq(
      'matched', 'by',
      alias($._member_path, $.qualified_identifier),
      repeat(seq(',', alias($._member_path, $.qualified_identifier))),
      optional(seq('where', $.expression)),
    ),

    // `else keep | else discard | else update [same [except …]] [if condition] [{ … }] [else keep | else discard]` (083).
    else_clause: $ => seq(
      'else',
      choice(
        'keep',
        'discard',
        $.else_update_clause,
      ),
    ),

    else_update_clause: $ => prec.right(seq(
      'update',
      optional(seq('same', optional($.except_clause))),
      optional(seq('if', $.expression)),
      optional(seq('{', repeat(seq($.assignment, $._item_end)), '}')),
      optional(seq('else', choice('keep', 'discard'))),
    )),

    except_clause: $ => seq(
      'except',
      alias($._member_path, $.qualified_identifier),
      repeat(seq(',', alias($._member_path, $.qualified_identifier))),
    ),

    update_statement: $ => seq(
      'update',
      $._type_name,
      $.identifier,
      choice(
        seq(
          repeat($.where_clause),
          optional($.order_by_clause),
          optional($.take_clause),
          optional($.skip_locked_clause),
          'set',
          '{',
          repeat(seq($.assignment, $._item_end)),
          '}',
        ),
        seq(
          $.update_matched_by_clause,
          '{',
          repeat(seq($.assignment, $._item_end)),
          '}',
          $.else_insert_clause,
        ),
      ),
    ),

    skip_locked_clause: $ => seq('skip', 'locked'),

    // `matched by member == value, … [where condition]` on an update (083).
    update_matched_by_clause: $ => seq(
      'matched', 'by',
      $.matched_key_assignment,
      repeat(seq(',', $.matched_key_assignment)),
      optional(seq('where', $.expression)),
    ),

    matched_key_assignment: $ => seq(
      alias($._member_path, $.qualified_identifier),
      alias('==', $.binary_operator),
      choice($.expression, $.null_literal),
    ),

    else_insert_clause: $ => seq(
      'else', 'insert',
      optional(seq('same', optional($.except_clause))),
      optional(seq('{', repeat(seq($.assignment, $._item_end)), '}')),
    ),

    delete_statement: $ => seq(
      'delete',
      $._type_name,
      $.identifier,
      repeat($.where_clause),
    ),

    // `refresh View` and `refresh View concurrently` (099). Both words are names elsewhere.
    refresh_statement: $ => seq('refresh', $._type_name, optional('concurrently')),

    // The call of a function that gives nothing (110): `name(…)`, or `module.name(…)` of another module.
    call_statement: $ => choice($.function_call, $.call_expression),

    with_clause: $ => seq(
      'with',
      $.identifier,
      '=',
      $._bound_command,
    ),

    _bound_command: $ => seq(
      '(',
      choice($.insert_statement, $.update_statement, $.delete_statement, $.expression),
      optional($.returning_clause),
      optional($.order_by_clause),
      ')',
    ),

    returning_clause: $ => seq(
      'returning',
      choice(
        seq(optional('one'), choice($.shape_expression, $.expression)),
        $._value_named_one,
      ),
    ),

    // Fields are separated by new lines or ';' (090); commas between items inside '{ … }' are rejected.
    shape_expression: $ => seq('{', repeat(seq($.shape_field, $._item_end)), '}'),
    shape_field: $ => choice(
      // free composition: x = path. One item of a map may take a shape, and the type it builds (047).
      seq(
        field('name', $._field_name),
        '=',
        choice(
          seq($.expression, optional(seq($.shape_expression, optional($.into_clause)))),
          // What one of several queries that are a source lacks (098).
          $.null_literal,
        ),
      ),
      // nested shape: writer: { … }, which may name the type that it builds (046).
      seq(field('name', $._field_name), ':', $.shape_expression, optional($.into_clause)),
      // One member of each element instead of an object (034): `titles: text`, `ids: writer.id`.
      seq(field('name', $._field_name), ':', field('member', $.qualified_identifier)),
      $.expression,                                               // bare column or path: title / u.id
    ),

    // A field may be named as a value is: what follows says which, as in `true = w.set`.
    _field_name: $ => choice(
      $.identifier,
      alias('true', $.identifier),
      alias('false', $.identifier),
    ),

    // The word in front of an assignment is `overwrite` (029). It is read as a name, so that a member, a parameter and
    // an alias may still be called that; the highlight query tells the word apart.
    assignment: $ => seq(
      optional(field('modifier', $.identifier)),
      choice($.member_expression, $.identifier),
      // The key of one item of a map (037): `p.titles[language] = title`.
      optional(seq('[', field('key', $.expression), ']')),
      choice('=', '+=', '-=', '??='),
      // 'null' is a value only where one is assigned (052).
      choice($.expression, $.null_literal),
    ),

    null_literal: $ => 'null',

    // --- Expressions ------------------------------------------------------
    // From the loosest: ?: , ??, ||, &&, comparison, & |, + -, * / %, unary, postfix (025).
    // '&', '|', '~' and a unary '+' are only written in a check.

    expression: $ => choice(
      $.member_expression,
      $.identifier,
      $.function_call,
      $.string_literal,
      $.number_literal,
      $.boolean_literal,
      $.parenthesized_expression,
      $.conditional_expression,
      $.binary_expression,
      $.not_expression,
      $.negation_expression,
      $.prefix_expression,
      $.call_expression,
      $.index_expression,
      $.cast_expression,
      $.zone_expression,
      $.null_test,
      $.membership_expression,
      $.subquery_expression,
    ),

    // A query in parentheses (026).
    // It begins with `from`, or with a `let` before it (107): any other word of a query may be the name of a parameter,
    // as in `(order)`. Or it is a list of queries that begins with the name of one, `(payments also refunds)` (128).
    subquery_expression: $ => seq(
      '(',
      choice(
        alias($._first_statement, $.query_statement),
        seq($.identifier, alias($._next_query, $.query_statement)),
      ),
      repeat($.query_statement),
      ')',
    ),
    _next_query: $ => seq($.also_clause, repeat(';')),
    _first_statement: $ => seq(choice($.from_clause, $.let_clause), repeat(';')),

    parenthesized_expression: $ => seq('(', $.expression, ')'),

    // A branch may be 'null' (052), which the compiler takes where the conditional is the value assigned.
    conditional_expression: $ => prec.right(1, seq(
      $.expression, '?', choice($.expression, $.null_literal), ':', choice($.expression, $.null_literal),
    )),

    binary_expression: $ => {
      const levels = [
        [prec.right, 2, '??'],
        [prec.left, 3, '||'],
        [prec.left, 4, '&&'],
        [prec.left, 5, choice('==', '!=', '<=', '>=', '<', '>', 'like')],
        [prec.left, 6, choice('&', '|')],
        [prec.left, 7, choice('+', '-')],
        [prec.left, 8, choice('*', '/', '%')],
      ];

      return choice(...levels.map(([associate, level, operator]) => associate(level, seq(
        $.expression,
        alias(operator, $.binary_operator),
        $.expression,
      ))));
    },

    not_expression: $ => prec(9, seq('!', $.expression)),
    negation_expression: $ => prec(9, seq('-', $.expression)),
    prefix_expression: $ => prec(9, seq(choice('+', '~'), $.expression)),
    null_test: $ => prec.left(5, seq($.expression, 'is', optional('not'), 'null')),
    membership_expression: $ => prec.left(5, seq(
      $.expression,
      optional('not'),
      'in',
      // A list, the name of one, or a member that is a collection of values (037).
      choice($.list_literal, $.identifier, alias($._member_path, $.qualified_identifier)),
    )),
    list_literal: $ => seq('[', optional(seq($.expression, repeat(seq(',', $.expression)))), ']'),

    // A function of the language (105), of the database (042) or an aggregate function (087). An aggregate may take a query directly inside
    // its parentheses without inner parentheses. That of another module is written `module.name(…)` (049), and
    // that of the language `std.name(…)` too. The value of a session, `session.name`, reads as a member.
    function_call: $ => prec(11, seq(
      field('function', $.identifier),
      '(',
      optional(choice(
        seq(alias($._first_statement, $.query_statement), repeat($.query_statement)),
        seq($.expression, repeat(seq(',', $.expression))),
      )),
      ')',
    )),

    member_expression: $ => prec.left(10, seq($.expression, choice('.', '?.'), $.identifier)),
    call_expression: $ => prec(11, seq(
      field('function', $.member_expression),
      '(',
      optional(seq($.expression, repeat(seq(',', $.expression)))),
      ')',
    )),

    // One item of a map by its key (047): `p.titles[locale]`.
    index_expression: $ => prec(11, seq(
      $.expression,
      '[',
      field('key', $.expression),
      ']',
    )),

    // Another type for a value (092), or a typed optional value inside a Json document (089):
    // `e.payload["customer"]["city"] as String`.
    cast_expression: $ => prec.left(10, seq(
      $.expression,
      'as',
      field('type', choice($.primitive_type, $.type_identifier)),
    )),

    // What the clocks of a time zone show at an instant (093): `s.sold_at in zone "America/Sao_Paulo"`. A list may be
    // called `zone` too, so the word is read as a name and the highlight query tells it apart. It is as loose as `in`,
    // which it begins as: the compiler binds it as tightly as a member.
    zone_expression: $ => prec.left(5, seq(
      $.expression,
      'in',
      field('word', $.identifier),
      field('zone', choice(
        $.string_literal,
        $.identifier,
        alias($._member_path, $.qualified_identifier),
      )),
    )),

    // --- Tokens -----------------------------------------------------------

    identifier: $ => /[a-zA-Z_][a-zA-Z0-9_]*/,

    string_literal: $ => token(seq('"', repeat(choice(/[^"\\]/, /\\./)), '"')),
    number_literal: $ => /(\d+(\.\d+)?|\.\d+)([eE][+-]?\d+)?/,
    boolean_literal: $ => choice('true', 'false'),

    // A line comment ends where C# ends a line, as in the compiler. A block comment does not nest.
    comment: $ => token(choice(
      seq('#', /[^\r\n\u0085\u2028\u2029]*/),
      seq('//', /[^\r\n\u0085\u2028\u2029]*/),
      seq('/*', /[^*]*\*+([^\/*][^*]*\*+)*/, '/'),
    )),
  },
});
