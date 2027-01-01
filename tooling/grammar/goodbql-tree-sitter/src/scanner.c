// External scanner for GoodbQL (.goql, Feature 090): decides line-ended items (Rules 1 to 9), member continuations
// across lines (Rule 5), command continuations vs command-tail separators, and top-level same-line annotations (Rule 7).

#include "tree_sitter/parser.h"

enum TokenType {
  LINE_END,
  MEMBER_LINE_END,
  COMMAND_END,
  SAME_LINE,
  ERROR_SENTINEL,
};

// Where C# ends a line, as the compiler lexer (Lexer.EndsLine) reads it.
static bool ends_line(int32_t c) { return c == '\r' || c == '\n' || c == 0x85 || c == 0x2028 || c == 0x2029; }

static bool is_horizontal_space(int32_t c) { return c == ' ' || c == '\t' || c == '\f' || c == '\v'; }

static bool is_ident_char(int32_t c) {
  return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
}

static bool word_equals(const char *a, const char *b) {
  unsigned i = 0;

  while (a[i] != '\0' && a[i] == b[i]) {
    i++;
  }

  return a[i] == '\0' && b[i] == '\0';
}

static unsigned read_word(TSLexer *lexer, char *word, unsigned capacity) {
  unsigned length = 0;

  while (is_ident_char(lexer->lookahead)) {
    if (length + 1 < capacity && lexer->lookahead < 0x80) {
      word[length++] = (char)lexer->lookahead;
    } else {
      word[0] = '\0';

      return 0;
    }

    lexer->advance(lexer, false);
  }

  word[length] = '\0';

  return length;
}

// Past what follows the '/*' of a block comment, which does not nest; sets `*saw_newline` if any line break stood
// inside the comment (Rule 8). Returns false if the comment is not closed.
static bool skip_block_comment(TSLexer *lexer, bool *saw_newline) {
  bool after_star = false;

  while (!lexer->eof(lexer)) {
    int32_t current = lexer->lookahead;

    if (ends_line(current)) {
      *saw_newline = true;
    }

    lexer->advance(lexer, false);

    if (after_star && current == '/') {
      return true;
    }

    after_star = current == '*';
  }

  return false;
}

// Skips blanks and comments (`#`, `//`, `/* ... */`), setting `*saw_newline` if any line break occurred (including
// inside a block comment). Returns false on a `/` that starts no comment or on an unclosed block comment.
static bool scan_trivia(TSLexer *lexer, bool *saw_newline) {
  for (;;) {
    int32_t current = lexer->lookahead;

    if (is_horizontal_space(current)) {
      lexer->advance(lexer, false);
      continue;
    }

    if (ends_line(current)) {
      *saw_newline = true;
      lexer->advance(lexer, false);
      continue;
    }

    if (current == '#') {
      while (!lexer->eof(lexer) && !ends_line(lexer->lookahead)) {
        lexer->advance(lexer, false);
      }

      continue;
    }

    if (current == '/') {
      lexer->advance(lexer, false);

      if (lexer->lookahead == '/') {
        while (!lexer->eof(lexer) && !ends_line(lexer->lookahead)) {
          lexer->advance(lexer, false);
        }

        continue;
      }

      if (lexer->lookahead == '*') {
        lexer->advance(lexer, false);

        if (!skip_block_comment(lexer, saw_newline)) {
          return false;
        }

        continue;
      }

      return false;
    }

    return true;
  }
}

// Whether the token starting at `lexer->lookahead` is `by` followed by `(` (Rule 5), as opposed to `by:` (a member
// named `by`).
static bool starts_by_paren(TSLexer *lexer) {
  char word[4];

  if (read_word(lexer, word, sizeof word) != 2 || !word_equals(word, "by")) {
    return false;
  }

  bool dummy = false;

  return scan_trivia(lexer, &dummy) && lexer->lookahead == '(';
}

// Punctuation that continues an expression or declaration across a line break (Rule 5).
static bool is_operator_continuation(int32_t c) {
  return c == '+' || c == '-' || c == '*' || c == '/' || c == '%' || c == '&' || c == '|' || c == '=' || c == '!' ||
         c == '<' || c == '>' || c == '.' || c == '?' || c == '(' || c == '[' || c == ',' || c == '{' || c == ':';
}

// Keyword operators (`is`, `in`, `not`, `like`, `as`) that continue an expression across a line break (Rule 5),
// unless followed by a line break or `=`/`:`/`.`/`;`/`}`/`)`/`,`/EOF where they begin a field, alias, or assignment.
static bool starts_word_operator_continuation(TSLexer *lexer) {
  char word[8];

  if (read_word(lexer, word, sizeof word) == 0) {
    return false;
  }

  if (!word_equals(word, "is") && !word_equals(word, "in") && !word_equals(word, "not") &&
      !word_equals(word, "like") && !word_equals(word, "as")) {
    return false;
  }

  bool saw_newline = false;

  if (!scan_trivia(lexer, &saw_newline) || saw_newline || lexer->eof(lexer)) {
    return false;
  }

  int32_t after = lexer->lookahead;

  return after != '=' && after != ':' && after != '.' && after != ';' && after != '}' && after != ')' &&
         after != ',';
}

// Words that continue an already-valid command (`insert`, `update`, `delete`) on the next line.
static bool starts_command_continuation(TSLexer *lexer) {
  char word[12];

  if (read_word(lexer, word, sizeof word) == 0) {
    return false;
  }

  return word_equals(word, "else") || word_equals(word, "where") || word_equals(word, "when") ||
         word_equals(word, "if");
}

// Words that start a command tail (`returning`, `order by`) on the same line after a command without needing `;`.
static bool starts_command_tail(TSLexer *lexer) {
  char word[12];

  if (read_word(lexer, word, sizeof word) == 0) {
    return false;
  }

  return word_equals(word, "returning") || word_equals(word, "order");
}

void *tree_sitter_goodbql_external_scanner_create(void) { return NULL; }

void tree_sitter_goodbql_external_scanner_destroy(void *payload) { (void)payload; }

unsigned tree_sitter_goodbql_external_scanner_serialize(void *payload, char *buffer) {
  (void)payload;
  (void)buffer;

  return 0;
}

void tree_sitter_goodbql_external_scanner_deserialize(void *payload, const char *buffer, unsigned length) {
  (void)payload;
  (void)buffer;
  (void)length;
}

bool tree_sitter_goodbql_external_scanner_scan(void *payload, TSLexer *lexer, const bool *valid_symbols) {
  (void)payload;

  if (valid_symbols[ERROR_SENTINEL]) {
    return false;
  }

  if (!valid_symbols[SAME_LINE] && !valid_symbols[MEMBER_LINE_END] && !valid_symbols[COMMAND_END] &&
      !valid_symbols[LINE_END]) {
    return false;
  }

  // Zero-width lookahead token: mark end before scanning trivia.
  lexer->mark_end(lexer);

  bool saw_newline = false;

  if (!scan_trivia(lexer, &saw_newline)) {
    return false;
  }

  bool at_eof = lexer->eof(lexer);
  int32_t next = at_eof ? 0 : lexer->lookahead;

  if (valid_symbols[SAME_LINE] && next == '@' && !saw_newline) {
    lexer->result_symbol = SAME_LINE;

    return true;
  }

  if (valid_symbols[MEMBER_LINE_END]) {
    if (next == ';') {
      return false;
    }

    if (at_eof || next == '}') {
      lexer->result_symbol = MEMBER_LINE_END;

      return true;
    }

    if (saw_newline) {
      if (next == '@' || next == '?' || next == '(' || next == '=' || next == ':') {
        return false;
      }

      if (next == 'b' && starts_by_paren(lexer)) {
        return false;
      }

      lexer->result_symbol = MEMBER_LINE_END;

      return true;
    }

    return false;
  }

  if (valid_symbols[COMMAND_END]) {
    if (next == ';') {
      return false;
    }

    if (at_eof || next == '}' || next == ')') {
      lexer->result_symbol = COMMAND_END;

      return true;
    }

    if (saw_newline) {
      if (is_operator_continuation(next) || starts_command_continuation(lexer)) {
        return false;
      }

      lexer->result_symbol = COMMAND_END;

      return true;
    }

    if (starts_command_tail(lexer)) {
      lexer->result_symbol = COMMAND_END;

      return true;
    }

    return false;
  }

  if (valid_symbols[LINE_END]) {
    if (next == ';') {
      return false;
    }

    if (at_eof || next == '}' || next == ')') {
      lexer->result_symbol = LINE_END;

      return true;
    }

    if (saw_newline) {
      if (is_operator_continuation(next) || starts_word_operator_continuation(lexer)) {
        return false;
      }

      lexer->result_symbol = LINE_END;

      return true;
    }

    return false;
  }

  return false;
}
