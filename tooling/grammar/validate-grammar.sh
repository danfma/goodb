#!/usr/bin/env bash
# Grammar validation for GoodbQL (Feature 011).
# Runs from tooling/grammar/. Verifies the portable grammar artifacts and, when the
# tree-sitter CLI is available, parses real + edge-case fixtures (escaped strings, a very
# large file) to catch regressions. Without the CLI, 'node' or 'jq' it skips what needs them,
# so that it is still useful in a minimal environment; in CI it fails instead.
set -euo pipefail

cd "$(dirname "$0")"
GRAMMAR_DIR="$PWD"
REPO_ROOT="$(cd ../.. && pwd)"

fail() { echo "✗ $1"; exit 1; }

# Everything written on the way goes here, and goes away however the script ends.
scratch="$(mktemp -d)"
trap 'rm -rf "$scratch"' EXIT

[ -z "${CI:-}" ] || command -v jq >/dev/null 2>&1 || fail "jq is needed to check the grammars"

# Generates the parser of the grammar in folder $1 and compares it with the committed parser.c, which editors compile.
generate_parser() {
  local parser="$1/src/parser.c" committed="$scratch/$1-src" made_with cli

  cp -R "$1/src" "$committed"
  ( cd "$1" && tree-sitter generate >/dev/null )
  cmp -s "$committed/parser.c" "$parser" && return

  # Another version writes other files from the same grammar, so the difference says nothing about the committed ones.
  made_with="$(sed -n '1s/.*tree-sitter v\([0-9.]*\).*/\1/p' "$committed/parser.c")"
  cli="$(tree-sitter --version | sed -n 's/^tree-sitter \([0-9.]*\).*/\1/p')"

  if [ -n "$made_with" ] && [ "$made_with" != "$cli" ]; then
    cp -R "$committed/." "$1/src/"
    fail "$parser was generated with tree-sitter $made_with and this CLI is $cli: install $made_with to compare them"
  fi

  fail "$parser was out of date: it is generated again, commit it"
}

echo "Validating GoodbQL grammars..."

# 1. TextMate grammars must be valid JSON.
if command -v jq >/dev/null 2>&1; then
  for textmate in goodbql-textmate/*.tmLanguage.json; do
    jq empty "$textmate" 2>/dev/null \
      && echo "✓ TextMate grammar is valid JSON: $textmate" \
      || fail "TextMate grammar is invalid JSON: $textmate"
  done
else
  echo "• jq not found — skipping TextMate JSON check"
fi

# The Zed extension holds copies of the queries: each must be its original.
same() {
  cmp -s "$1" "$2" || fail "$2 is not a copy of $1"
}

for query in highlights outline indents; do
  same "goodbql-tree-sitter/src/$query.scm" "../zed-goodbql/languages/goodbql/$query.scm"
done

for query in highlights injections outline indents; do
  same "goml-tree-sitter/src/$query.scm" "../zed-goodbql/languages/goml/$query.scm"
done

# A query file stands alone, so that of migrations repeats how the names of a '@check' are captured.
of_checks() {
  grep '^(argument (expression ' "$1/src/highlights.scm" || fail "$1 has no rule for the names of a '@check'"
}

[ "$(of_checks goodbql-tree-sitter)" = "$(of_checks goml-tree-sitter)" ] \
  || fail "the queries of the names of a '@check' differ between schemas and migrations"

# The plugin of Orca holds copies of the TextMate grammars, as Orca refuses a path out of its folder.
for textmate in goodbql goml; do
  same "goodbql-textmate/$textmate.tmLanguage.json" "../orca-goodbql/syntaxes/$textmate.tmLanguage.json"
done

echo "✓ the extensions have the grammars and queries of this folder"

# A TextMate grammar stands alone, so that of migrations repeats what a type, a text and a number are.
if command -v jq >/dev/null 2>&1; then
  for rule in type string number constant word-operators member-access annotation arguments identifier; do
    # '-e' fails on a rule that is not there, which would otherwise be the same nothing in both.
    of_schemas="$(jq -ecS --arg rule "$rule" '.repository[$rule]' goodbql-textmate/goodbql.tmLanguage.json)" \
      || fail "the TextMate rule '$rule' is not in the grammar of schemas"
    [ "$of_schemas" = "$(jq -cS --arg rule "$rule" '.repository[$rule]' goodbql-textmate/goml.tmLanguage.json)" ] \
      || fail "the TextMate rule '$rule' differs between schemas and migrations"
  done

  echo "✓ TextMate grammars agree on types, texts, numbers, constants and annotations"
fi

# 2. Each tree-sitter grammar.js must look like a grammar definition.
for grammar in goodbql-tree-sitter goml-tree-sitter; do
  [ -f "$grammar/grammar.js" ] || fail "$grammar/grammar.js not found"
  grep -q "module.exports = grammar" "$grammar/grammar.js" \
    && echo "✓ $grammar/grammar.js looks like a valid grammar definition" \
    || fail "$grammar/grammar.js does not look like a valid grammar"
done

# 3. Edge-case fixtures must exist (spec.md Edge Cases: escaped/raw strings, special chars).
for fx in fixtures/edge-cases.goql fixtures/queries-026.goql fixtures/migration.goml fixtures/without-transaction.goml \
  fixtures/quoting.goml fixtures/recovery.goml fixtures/functions.goml; do
  [ -f "$fx" ] && echo "✓ fixture present: $fx" || fail "missing fixture: $fx"
done

# Where the body of a 'sql' block ends is decided twice: by the scanner of the compiler and by scanner.c. Their cases are
# listed once, beside the tests of the compiler, and the corpus of this grammar is made from that list.
if command -v jq >/dev/null 2>&1; then
  cases="$REPO_ROOT/tests/Goodb.Language.Tests/Migrations/sql-block-cases.json"
  corpus=goml-tree-sitter/test/corpus/sql_block_cases.txt
  generated="$scratch/sql_block_cases.txt"

  # A body that does not end at the '}' written after it leaves an error behind, and so does one that is not closed.
  jq -r '
    to_entries[] | .key as $i | .value
    # A misspelled word would otherwise change what a case says.
    | (if (.body | type == "string") and (.databases | IN("postgres", "sqlite", "both"))
          and (.result | IN("closes", "closes-elsewhere", "databases-differ", "not-closed"))
       then . else error("no body, or unknown databases or result, in case \($i + 1)") end)
    | (if .databases == "both" then "sql" else "\(.databases)::sql" end) as $sql
    | (.result == "closes" or .result == "databases-differ") as $ends
    | (if .databases == "both" then "" else " (dialect)" end) as $dialect
    | "==================\nCase \($i + 1): \(.result), \(.databases)\n"
      + (if $ends then "" else ":error\n" end)
      + "==================\n\n\($sql) {\(.body)}\ntodo;\n\n---\n\n"
      + (if $ends then "(source_file (sql_block\($dialect) body: (sql_body)) (todo_statement))\n" else "" end)
  ' "$cases" > "$generated" || fail "the cases of 'sql' blocks are not valid: $cases"

  if ! cmp -s "$generated" "$corpus"; then
    cp "$generated" "$corpus"
    fail "$corpus was out of date: it is generated again, commit it"
  fi

  echo "✓ the corpus of 'sql' blocks is that of the list of cases"
else
  echo "• jq not found — skipping the check of the cases of 'sql' blocks"
fi

# 4. Tests that name the scope of a word, read with the library that VS Code reads TextMate grammars with.
textmate_tests=goodbql-textmate/test
has_node=false

if command -v node >/dev/null 2>&1 && command -v npm >/dev/null 2>&1; then
  has_node=true
  # What is installed is used again while it is that of the lock file, so that only the first run needs the network.
  installed="$textmate_tests/node_modules/.installed-lock.json"
  cmp -s "$textmate_tests/package-lock.json" "$installed" \
    || { ( cd "$textmate_tests" && npm ci --no-audit --no-fund >/dev/null ) && cp "$textmate_tests/package-lock.json" "$installed"; } \
    || fail "could not install what the TextMate tests need"
  node "$textmate_tests/scopes.mjs" || fail "TextMate scope tests failed"
  echo "✓ TextMate scope tests passed"
elif [ -n "${CI:-}" ]; then
  fail "node and npm are needed for the TextMate tests"
else
  echo "• node or npm not found — skipping the TextMate tests"
fi

# 5. If the tree-sitter CLI is available, generate the parser and parse fixtures + a very
#    large generated file (large-file edge case) with NO parse errors.
if command -v tree-sitter >/dev/null 2>&1; then
  echo "• tree-sitter CLI found — generating parser and parsing fixtures + real samples"
  generate_parser goodbql-tree-sitter

  parse() {
    # tree-sitter parse exits non-zero and prints (ERROR ...) nodes on failure.
    ( cd goodbql-tree-sitter && tree-sitter parse "$1" >/dev/null 2>&1 ) \
      && echo "  ✓ parsed: ${1#"$REPO_ROOT"/}" \
      || fail "parse errors in $1"
  }

  # The corpus states the tree of each schema form, annotations included; the highlight tests, what each name and word is
  # highlighted as.
  ( cd goodbql-tree-sitter && tree-sitter test >/dev/null 2>&1 ) \
    && echo "  ✓ corpus and highlight tests passed" \
    || fail "tests failed (run 'tree-sitter test' in goodbql-tree-sitter)"

  # Every schema of the repository, so the grammar keeps pace with the DSL (FR-005 / SC-005).
  sources=0

  while IFS= read -r -d '' source; do
    parse "$REPO_ROOT/$source"
    sources=$((sources + 1))
  done < <(git -C "$REPO_ROOT" ls-files -z '*.goql')

  [ "$sources" -gt 0 ] || fail "no .goql file was found in the repository"

  # Large-file edge case: synthesize ~2000 entities and confirm it parses.
  big="$scratch/big.goql"
  {
    echo "module big;"
    for i in $(seq 1 2000); do
      printf '@table("e%d") entity E%d { id: Uuid @primary; name: String; n: Int; }\n' "$i" "$i"
    done
  } > "$big"
  ( cd goodbql-tree-sitter && tree-sitter parse "$big" >/dev/null 2>&1 ) \
    && echo "  ✓ parsed large generated file (2000 entities) without errors" \
    || fail "parse errors in large generated file"

  # Highlight, outline, and indent queries must stay valid against the grammar.
  for query in highlights outline indents; do
    ( cd goodbql-tree-sitter && tree-sitter query "src/$query.scm" \
        "$GRAMMAR_DIR/fixtures/edge-cases.goql" >/dev/null 2>&1 ) \
      && echo "  ✓ $query.scm query is valid against the grammar" \
      || fail "$query.scm query failed to compile against the grammar"
  done

  # Migrations (031). The grammar extends that of schemas and has a scanner of its own for the body of 'sql'.
  # A change of the grammar of schemas changes its parser too.
  generate_parser goml-tree-sitter

  # The corpus holds where 'sql' blocks end and what a migration is read as; the highlight tests, what is highlighted
  # again after a mistake and which words are names.
  ( cd goml-tree-sitter && tree-sitter test >/dev/null 2>&1 ) \
    && echo "  ✓ migration corpus and highlight tests passed" \
    || fail "migration tests failed (run 'tree-sitter test' in goml-tree-sitter)"

  parse_migration() {
    ( cd goml-tree-sitter && tree-sitter parse "$1" >/dev/null 2>&1 )
  }

  # Every migration of the repository. The one of the mistakes has to have them, and no other any.
  migrations=0

  while IFS= read -r -d '' source; do
    if [ "$source" = tooling/grammar/fixtures/recovery.goml ]; then
      ! parse_migration "$REPO_ROOT/$source" || fail "no parse error in $source, which holds mistakes"
    else
      parse_migration "$REPO_ROOT/$source" && echo "  ✓ parsed: $source" || fail "parse errors in $source"
    fi

    migrations=$((migrations + 1))
  done < <(git -C "$REPO_ROOT" ls-files -z '*.goml' ':!:tooling/grammar/*/test/*')

  [ "$migrations" -gt 0 ] || fail "no .goml file was found in the repository"

  big="$scratch/big.goml"
  {
    echo "module big;"
    for i in $(seq 1 2000); do
      printf 'create entity E%d { id: Uuid @primary; name: String; }\npostgres::sql { SELECT $$ } $$, %d; }\n' "$i" "$i"
    done
  } > "$big"
  parse_migration "$big" \
    && echo "  ✓ parsed large generated migration (2000 entities and sql blocks) without errors" \
    || fail "parse errors in large generated migration"

  for query in highlights injections outline indents; do
    ( cd goml-tree-sitter && tree-sitter query "src/$query.scm" \
        "$GRAMMAR_DIR/fixtures/quoting.goml" >/dev/null 2>&1 ) \
      && echo "  ✓ goml $query.scm query is valid against the grammar" \
      || fail "goml $query.scm query failed to compile against the grammar"
  done

  # Where an item ends is decided by the compiler (ItemEnd) and by the scanner of each grammar. Their examples are listed
  # once, beside the tests of the compiler: a text has the tree of what it means, and one that is refused has an error.
  if command -v jq >/dev/null 2>&1; then
    line_ends="$REPO_ROOT/tests/Goodb.Language.Tests/LineEnds/line-end-cases.json"
    count="$(jq length "$line_ends")" || fail "the cases of line ends are not valid: $line_ends"
    [ "$count" -gt 0 ] || fail "no case of line ends was found in $line_ends"

    # Field $2 of case $1, without the new line that '$(…)' would take away.
    of_case() { jq -j --argjson i "$1" --arg field "$2" '.[$i][$field] // ""' "$line_ends"; }

    # The tree of file $1, without places. It fails where the tree has an error.
    tree_of() {
      case "$1" in
        *.goml) ( cd goml-tree-sitter && tree-sitter parse --no-ranges "$1" 2>/dev/null ) ;;
        *) ( cd goodbql-tree-sitter && tree-sitter parse --no-ranges "$1" 2>/dev/null ) ;;
      esac
    }

    for ((i = 0; i < count; i++)); do
      name="$(of_case "$i" name)"
      text="$scratch/text.$(of_case "$i" language)"
      means="$scratch/means.$(of_case "$i" language)"
      of_case "$i" text > "$text"
      of_case "$i" means > "$means"

      if [ -s "$means" ]; then
        tree_of "$text" > "$scratch/text.tree" || fail "line ends: parse errors in '$name'"
        tree_of "$means" > "$scratch/means.tree" || fail "line ends: parse errors in what '$name' means"
        cmp -s "$scratch/text.tree" "$scratch/means.tree" || fail "line ends: '$name' is not read as what it means"
      elif [ "$(of_case "$i" grammars)" = take ]; then
        tree_of "$text" >/dev/null || fail "line ends: parse errors in '$name', which the grammars take"
      else
        ! tree_of "$text" >/dev/null || fail "line ends: no parse error in '$name', which the compiler refuses"
      fi
    done

    echo "  ✓ both grammars end an item as the compiler does ($count cases)"
  else
    echo "• jq not found — skipping the cases of line ends"
  fi

  # The two kinds of grammar agree on what each word of every .goql and .goml file is.
  if "$has_node"; then
    node "$textmate_tests/parity.mjs" || fail "the TextMate and tree-sitter grammars disagree"
    echo "  ✓ TextMate and tree-sitter grammars agree"
  fi
elif [ -n "${CI:-}" ]; then
  fail "the tree-sitter CLI is needed to check the grammars"
else
  echo "• tree-sitter CLI not found — skipping parser-level fixture checks"
  echo "  (install with: npm i -g tree-sitter-cli, then re-run for full validation)"
fi

echo "GoodbQL grammar validation passed."
