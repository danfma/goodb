// The end of the body of a 'sql' block of a migration: the '}' that closes it, counting braces outside of what the
// database reads as one piece (spec 031, "`sql`"). It is SqlReading of the compiler, written in C; a change in the one
// is a change in the other. A block for both databases is read by the rules of each. Where they disagree the compiler
// refuses the block, and the later end is taken here, as the compiler takes it to read the rest of the file.

#include <string.h>

#include "tree_sitter/alloc.h"
#include "tree_sitter/array.h"
#include "tree_sitter/parser.h"

enum TokenType {
  SQL_BODY,
  SQL_BODY_POSTGRES,
  SQL_BODY_SQLITE,
  MISSING_SEMICOLON,
  ERROR_SENTINEL,
};

// What was advanced over, so that the second database reads the same text as the first. The lexer stands at the
// character after it.
typedef struct {
  TSLexer *lexer;
  Array(int32_t) text;
} Source;

typedef struct {
  Source *source;
  bool is_postgres;
  uint32_t pos;
  int32_t braces;
  bool is_unclosed;
} Reading;

// The character at `index`, or 0 past the end of the file.
static int32_t char_at(Source *source, uint32_t index) {
  if (index < source->text.size) {
    return source->text.contents[index];
  }

  while (source->text.size < index && !source->lexer->eof(source->lexer)) {
    array_push(&source->text, source->lexer->lookahead);
    source->lexer->advance(source->lexer, false);
  }

  return source->text.size == index && !source->lexer->eof(source->lexer) ? source->lexer->lookahead : 0;
}

static bool is_end(Source *source, uint32_t index) {
  return char_at(source, index) == 0 && index >= source->text.size && source->lexer->eof(source->lexer);
}

static int32_t at(Reading *reading, uint32_t index) { return char_at(reading->source, index); }

static bool is_digit(int32_t c) { return c >= '0' && c <= '9'; }

// Every character beyond ASCII is part of a name for both databases.
static bool is_name_character(int32_t c) {
  return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || is_digit(c) || c == '_' || c == '$' || c >= 0x80;
}

static bool is_blank(int32_t c) { return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\f' || c == '\v'; }

static void unclosed(Reading *reading) {
  reading->is_unclosed = true;

  while (!is_end(reading->source, reading->pos)) {
    reading->pos++;
  }
}

// PostgreSQL ends a '--' comment at either end of line, SQLite at '\n' alone.
static void skip_line_comment(Reading *reading) {
  while (!is_end(reading->source, reading->pos)) {
    int32_t current = at(reading, reading->pos);

    if (current == '\n' || (reading->is_postgres && current == '\r')) {
      return;
    }

    reading->pos++;
  }
}

// PostgreSQL nests them.
static void skip_block_comment(Reading *reading) {
  uint32_t depth = 1;
  reading->pos += 2;

  while (depth > 0 && !is_end(reading->source, reading->pos)) {
    int32_t current = at(reading, reading->pos);

    if (current == '*' && at(reading, reading->pos + 1) == '/') {
      depth--;
      reading->pos += 2;
    } else if (reading->is_postgres && current == '/' && at(reading, reading->pos + 1) == '*') {
      depth++;
      reading->pos += 2;
    } else {
      reading->pos++;
    }
  }

  if (depth > 0) {
    unclosed(reading);
  }
}

// The quote doubled stands for itself.
static void skip_quoted(Reading *reading, int32_t quote) {
  reading->pos++;

  while (!is_end(reading->source, reading->pos)) {
    if (at(reading, reading->pos) != quote) {
      reading->pos++;
    } else if (at(reading, reading->pos + 1) == quote) {
      reading->pos += 2;
    } else {
      reading->pos++;

      return;
    }
  }

  unclosed(reading);
}

// The quote that continues a string that closed before `from`, or 0: only blanks and '--' comments, with a new line
// among them, stand between.
static uint32_t continuation_after(Reading *reading, uint32_t from) {
  uint32_t index = from;
  bool has_new_line = false;

  while (!is_end(reading->source, index)) {
    int32_t current = at(reading, index);

    if (current == '\n' || current == '\r') {
      has_new_line = true;
      index++;
    } else if (is_blank(current)) {
      index++;
    } else if (current == '-' && at(reading, index + 1) == '-') {
      while (!is_end(reading->source, index) && at(reading, index) != '\n' && at(reading, index) != '\r') {
        index++;
      }
    } else {
      return has_new_line && current == '\'' ? index : 0;
    }
  }

  return 0;
}

// E'…', and the parts that continue it on further lines, which PostgreSQL reads by the same rules.
static void skip_escape_string(Reading *reading) {
  reading->pos++;

  while (!is_end(reading->source, reading->pos)) {
    int32_t current = at(reading, reading->pos);

    if (current == '\\') {
      reading->pos++;

      if (!is_end(reading->source, reading->pos)) {
        reading->pos++;
      }
    } else if (current != '\'') {
      reading->pos++;
    } else if (at(reading, reading->pos + 1) == '\'') {
      reading->pos += 2;
    } else {
      uint32_t quote = continuation_after(reading, reading->pos + 1);

      if (quote == 0) {
        reading->pos++;

        return;
      }

      reading->pos = quote + 1;
    }
  }

  unclosed(reading);
}

// '$tag$ … $tag$' or '$$ … $$'; otherwise '$' stands alone, as in '$1'.
static void read_dollar(Reading *reading) {
  uint32_t end = reading->pos + 1;

  if (is_digit(at(reading, end))) {
    while (is_digit(at(reading, end))) {
      end++;
    }

    reading->pos = end;

    return;
  }

  while (is_name_character(at(reading, end)) && at(reading, end) != '$') {
    end++;
  }

  if (at(reading, end) != '$') {
    reading->pos++;

    return;
  }

  uint32_t start = reading->pos;
  uint32_t length = end + 1 - start;
  uint32_t index = end + 1;

  // The delimiter starts with the only '$' that may open it again, so no character is compared more than twice.
  while (!is_end(reading->source, index)) {
    uint32_t matched = 0;

    while (matched < length && !is_end(reading->source, index + matched) &&
           at(reading, index + matched) == at(reading, start + matched)) {
      matched++;
    }

    if (matched == length) {
      reading->pos = index + length;

      return;
    }

    index++;
  }

  reading->pos = index;
  unclosed(reading);
}

// '$name', '@name', ':name' and '#name' of SQLite, with the '::' and the '(…)' without blanks that such a name takes.
static void skip_variable(Reading *reading) {
  reading->pos++;

  while (is_name_character(at(reading, reading->pos)) ||
         (at(reading, reading->pos) == ':' && at(reading, reading->pos + 1) == ':')) {
    reading->pos += at(reading, reading->pos) == ':' ? 2 : 1;
  }

  if (at(reading, reading->pos) != '(') {
    return;
  }

  uint32_t end = reading->pos + 1;

  // A vertical tab does not end it.
  while (!is_end(reading->source, end) && at(reading, end) != ')' &&
         (!is_blank(at(reading, end)) || at(reading, end) == '\v')) {
    end++;
  }

  reading->pos = at(reading, end) == ')' ? end + 1 : end;
}

static void read_word_number_or_symbol(Reading *reading) {
  int32_t current = at(reading, reading->pos);

  if (is_digit(current)) {
    // A '$' ends a number: what follows it may open a dollar quote.
    while (is_name_character(at(reading, reading->pos)) && at(reading, reading->pos) != '$') {
      reading->pos++;
    }

    return;
  }

  if (!is_name_character(current) || current == '$') {
    reading->pos++;

    return;
  }

  uint32_t start = reading->pos;

  while (is_name_character(at(reading, reading->pos))) {
    reading->pos++;
  }

  // Only a whole word 'E' starts a string with backslash escapes.
  if (reading->is_postgres && reading->pos == start + 1 && (current == 'e' || current == 'E') &&
      at(reading, reading->pos) == '\'') {
    skip_escape_string(reading);
  }
}

// One piece: blank, a comment, something quoted, a word, a number or one character.
static void read_piece(Reading *reading) {
  int32_t current = at(reading, reading->pos);

  if (current == '-' && at(reading, reading->pos + 1) == '-') {
    skip_line_comment(reading);
  } else if (current == '/' && at(reading, reading->pos + 1) == '*') {
    skip_block_comment(reading);
  } else if (current == '\'' || current == '"' || (current == '`' && !reading->is_postgres)) {
    skip_quoted(reading, current);
  } else if (current == '[' && !reading->is_postgres) {
    while (!is_end(reading->source, reading->pos) && at(reading, reading->pos) != ']') {
      reading->pos++;
    }

    if (is_end(reading->source, reading->pos)) {
      unclosed(reading);
    } else {
      reading->pos++;
    }
  } else if (current == '$' && reading->is_postgres) {
    read_dollar(reading);
  } else if ((current == '$' || current == '@' || current == ':' || current == '#') && !reading->is_postgres &&
             is_name_character(at(reading, reading->pos + 1))) {
    skip_variable(reading);
  } else if (current == '{') {
    reading->braces++;
    reading->pos++;
  } else if (current == '}') {
    reading->braces--;
    reading->pos++;
  } else {
    read_word_number_or_symbol(reading);
  }
}

// Reads the body by the rules of one database, and says whether it ends. The token is marked to end at the '}' when
// that is further than what was read before: of two readings that end, the later end stays.
static bool read_body(Source *source, bool is_postgres, uint32_t *end) {
  Reading reading = {.source = source, .is_postgres = is_postgres};

  while (!is_end(source, reading.pos)) {
    if (at(&reading, reading.pos) == '}' && reading.braces == 0) {
      if (reading.pos >= source->text.size) {
        source->lexer->mark_end(source->lexer);
      }

      *end = reading.pos;

      return true;
    }

    read_piece(&reading);
  }

  return false;
}

// Where C# ends a line, which is where a line comment of a migration ends.
static bool ends_line(int32_t c) { return c == '\r' || c == '\n' || c == 0x85 || c == 0x2028 || c == 0x2029; }

// Past what follows the '/*' of a block comment, which does not nest; false when it is not closed.
static bool skip_migration_block_comment(TSLexer *lexer) {
  bool after_star = false;

  while (!lexer->eof(lexer)) {
    int32_t current = lexer->lookahead;
    lexer->advance(lexer, false);

    if (after_star && current == '/') {
      return true;
    }

    after_star = current == '*';
  }

  return false;
}

// Past blanks and the comments of a migration; false at a '/' that starts no comment, which is already consumed, and at
// a comment that is not closed.
static bool skip_trivia(TSLexer *lexer) {
  for (;;) {
    int32_t current = lexer->lookahead;

    if (current == ' ' || current == '\t' || ends_line(current)) {
      lexer->advance(lexer, false);

      continue;
    }

    if (current == '/') {
      lexer->advance(lexer, false);

      if (lexer->lookahead == '*') {
        lexer->advance(lexer, false);

        if (!skip_migration_block_comment(lexer)) {
          return false;
        }

        continue;
      }

      if (lexer->lookahead != '/') {
        return false;
      }
    } else if (current != '#') {
      return true;
    }

    while (!lexer->eof(lexer) && !ends_line(lexer->lookahead)) {
      lexer->advance(lexer, false);
    }
  }
}

// Reads the name ahead into `word`, which holds nothing when the name is longer than any word looked for or has a
// character beyond ASCII.
static void read_name(TSLexer *lexer, char *word, size_t size) {
  size_t length = 0;
  bool fits = true;

  while (is_name_character(lexer->lookahead)) {
    fits = fits && length + 1 < size && lexer->lookahead < 0x80;

    if (fits) {
      word[length++] = (char)lexer->lookahead;
    }

    lexer->advance(lexer, false);
  }

  word[fits ? length : 0] = '\0';
}

// Past '::'; false where it is not.
static bool skip_scope(TSLexer *lexer) {
  for (int i = 0; i < 2; i++) {
    if (lexer->lookahead != ':') {
      return false;
    }

    lexer->advance(lexer, false);
  }

  return true;
}

// Whether 'sql {', 'postgres::sql {' or 'sqlite::sql {' come next. The token is empty: what is read here is read again.
static bool is_before_sql_block(TSLexer *lexer) {
  char word[sizeof "postgres"];

  lexer->mark_end(lexer);

  if (!skip_trivia(lexer)) {
    return false;
  }

  read_name(lexer, word, sizeof word);

  if (strcmp(word, "postgres") == 0 || strcmp(word, "sqlite") == 0) {
    if (!skip_trivia(lexer) || !skip_scope(lexer) || !skip_trivia(lexer)) {
      return false;
    }

    read_name(lexer, word, sizeof word);
  }

  return strcmp(word, "sql") == 0 && skip_trivia(lexer) && lexer->lookahead == '{';
}

void *tree_sitter_goml_external_scanner_create(void) { return NULL; }

void tree_sitter_goml_external_scanner_destroy(void *payload) { (void)payload; }

unsigned tree_sitter_goml_external_scanner_serialize(void *payload, char *buffer) {
  (void)payload;
  (void)buffer;

  return 0;
}

void tree_sitter_goml_external_scanner_deserialize(void *payload, const char *buffer, unsigned length) {
  (void)payload;
  (void)buffer;
  (void)length;
}

bool tree_sitter_goml_external_scanner_scan(void *payload, TSLexer *lexer, const bool *valid_symbols) {
  (void)payload;

  if (valid_symbols[ERROR_SENTINEL]) {
    return false;
  }

  enum TokenType token;

  if (valid_symbols[SQL_BODY]) {
    token = SQL_BODY;
  } else if (valid_symbols[SQL_BODY_POSTGRES]) {
    token = SQL_BODY_POSTGRES;
  } else if (valid_symbols[SQL_BODY_SQLITE]) {
    token = SQL_BODY_SQLITE;
  } else if (valid_symbols[MISSING_SEMICOLON] && is_before_sql_block(lexer)) {
    lexer->result_symbol = MISSING_SEMICOLON;

    return true;
  } else {
    return false;
  }

  // An empty body is no token.
  if (lexer->eof(lexer) || lexer->lookahead == '}') {
    return false;
  }

  Source source = {.lexer = lexer};
  array_init(&source.text);

  uint32_t end = 0;
  bool ends = true;

  if (token != SQL_BODY_SQLITE) {
    ends = read_body(&source, true, &end);
  }

  if (token != SQL_BODY_POSTGRES) {
    ends = read_body(&source, false, &end) && ends;
  }

  if (!ends) {
    // Without an end the body runs to the end of the file, as the compiler reads it.
    while (!lexer->eof(lexer)) {
      lexer->advance(lexer, false);
    }

    lexer->mark_end(lexer);
  }

  array_delete(&source.text);
  lexer->result_symbol = token;

  return true;
}
