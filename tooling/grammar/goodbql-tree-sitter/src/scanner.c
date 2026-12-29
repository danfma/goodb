// External scanner for GoodbQL (.goql, Feature 090): decides line-ended items (Rules 1 to 9), member continuations
// across lines (Rule 5), and top-level same-line annotations (Rule 7).

#include "tree_sitter/parser.h"

enum TokenType {
  LINE_END,
  MEMBER_LINE_END,
  SAME_LINE,
  ERROR_SENTINEL,
};

// Where C# ends a line, as the compiler lexer (Lexer.EndsLine) reads it.
static bool ends_line(int32_t c) { return c == '\r' || c == '\n' || c == 0x85 || c == 0x2028 || c == 0x2029; }

static bool is_horizontal_space(int32_t c) { return c == ' ' || c == '\t' || c == '\f' || c == '\v'; }

static bool is_ident_char(int32_t c) {
  return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
}

// Whether the identifier at `lexer->lookahead` is a Rule-5 clause continuation word (such as `else`, `where`, `set`,
// `returning`, `matched`, `order`, `take`, `skip`, `when`, `into`, `if`, `except`, `run`).
static bool starts_continuation_word(TSLexer *lexer) {
  char word[12];
  unsigned length = 0;

  while (is_ident_char(lexer->lookahead)) {
    if (length + 1 < sizeof word && lexer->lookahead < 0x80) {
      word[length++] = (char)lexer->lookahead;
    } else {
      return false;
    }

    lexer->advance(lexer, false);
  }

  word[length] = '\0';

  if (length == 0) {
    return false;
  }

  static const char *const words[] = {
      "else", "where", "set", "returning", "matched", "order", "take", "skip", "when", "into", "if", "except", "run",
  };

  for (unsigned i = 0; i < sizeof words / sizeof words[0]; i++) {
    const char *w = words[i];
    unsigned j = 0;

    while (w[j] != '\0' && w[j] == word[j]) {
      j++;
    }

    if (w[j] == '\0' && word[j] == '\0') {
      return true;
    }
  }

  return false;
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
  if (lexer->lookahead != 'b') {
    return false;
  }

  lexer->advance(lexer, false);

  if (lexer->lookahead != 'y') {
    return false;
  }

  lexer->advance(lexer, false);

  if (is_ident_char(lexer->lookahead)) {
    return false;
  }

  bool dummy = false;

  return scan_trivia(lexer, &dummy) && lexer->lookahead == '(';
}

// Temporary Stage-1 compatibility: whether one or more annotations on a later line end in `;` or `=`.
static bool annotations_end_in_semicolon_or_equals(TSLexer *lexer) {
  bool dummy = false;

  while (lexer->lookahead == '@') {
    lexer->advance(lexer, false);

    while (is_ident_char(lexer->lookahead) || lexer->lookahead == ':') {
      lexer->advance(lexer, false);
    }

    if (!scan_trivia(lexer, &dummy)) {
      return false;
    }

    if (lexer->lookahead == '(') {
      int depth = 1;
      lexer->advance(lexer, false);

      while (depth > 0 && !lexer->eof(lexer)) {
        int32_t c = lexer->lookahead;

        if (c == '"') {
          lexer->advance(lexer, false);

          while (!lexer->eof(lexer) && lexer->lookahead != '"') {
            if (lexer->lookahead == '\\') {
              lexer->advance(lexer, false);
            }

            if (!lexer->eof(lexer)) {
              lexer->advance(lexer, false);
            }
          }

          if (!lexer->eof(lexer)) {
            lexer->advance(lexer, false);
          }

          continue;
        }

        if (c == '(') {
          depth++;
        } else if (c == ')') {
          depth--;
        }

        lexer->advance(lexer, false);
      }

      if (!scan_trivia(lexer, &dummy)) {
        return false;
      }
    }
  }

  return lexer->lookahead == ';' || lexer->lookahead == '=';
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

  if (!valid_symbols[SAME_LINE] && !valid_symbols[MEMBER_LINE_END] && !valid_symbols[LINE_END]) {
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

  if (valid_symbols[SAME_LINE] && next == '@') {
    if (!saw_newline || annotations_end_in_semicolon_or_equals(lexer)) {
      lexer->result_symbol = SAME_LINE;

      return true;
    }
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
      if (next == '@' || next == '?' || next == '(' || next == '=') {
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

  if (valid_symbols[LINE_END]) {
    if (next == ';') {
      return false;
    }

    if (at_eof || next == '}') {
      lexer->result_symbol = LINE_END;

      return true;
    }

    if (saw_newline) {
      if (next == ',' || next == '{' || next == '?' || next == '(') {
        return false;
      }

      if (starts_continuation_word(lexer)) {
        return false;
      }

      lexer->result_symbol = LINE_END;

      return true;
    }

    return false;
  }

  return false;
}
