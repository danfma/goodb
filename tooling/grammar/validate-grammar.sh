#!/usr/bin/env bash
# Grammar validation for GoodbQL (Feature 011).
# Runs from tooling/grammar/. Verifies the portable grammar artifacts and, when the
# tree-sitter CLI is available, parses real + edge-case fixtures (escaped strings, a very
# large file) to catch regressions. Without the CLI it falls back to structural checks so
# the script is still useful in minimal environments (and in CI as a smoke gate).
set -euo pipefail

cd "$(dirname "$0")"
GRAMMAR_DIR="$PWD"
REPO_ROOT="$(cd ../.. && pwd)"

fail() { echo "✗ $1"; exit 1; }

# Everything written on the way goes here, and goes away however the script ends.
scratch="$(mktemp -d)"
trap 'rm -rf "$scratch"' EXIT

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

# 1. TextMate grammar must be valid JSON.
if command -v jq >/dev/null 2>&1; then
  jq empty goodbql-textmate/goodbql.tmLanguage.json 2>/dev/null \
    && echo "✓ TextMate grammar is valid JSON" \
    || fail "TextMate grammar is invalid JSON"
else
  echo "• jq not found — skipping TextMate JSON check"
fi

# 2. Tree-sitter grammar.js must look like a grammar definition.
if [ -f goodbql-tree-sitter/grammar.js ]; then
  grep -q "module.exports = grammar" goodbql-tree-sitter/grammar.js \
    && echo "✓ Tree-sitter grammar.js looks like a valid grammar definition" \
    || fail "Tree-sitter grammar.js does not look like a valid grammar"
else
  fail "Tree-sitter grammar.js not found"
fi

# 3. Edge-case fixtures must exist (spec.md Edge Cases: escaped/raw strings, special chars).
for fx in fixtures/edge-cases.goql; do
  [ -f "$fx" ] && echo "✓ fixture present: $fx" || fail "missing fixture: $fx"
done

# 4. If the tree-sitter CLI is available, generate the parser and parse fixtures + a very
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

  # The corpus states the tree of each schema form, annotations included.
  ( cd goodbql-tree-sitter && tree-sitter test >/dev/null 2>&1 ) \
    && echo "  ✓ corpus passed" \
    || fail "corpus failed (run 'tree-sitter test' in goodbql-tree-sitter)"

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
      printf '@table("e%d") entity E%d { @primary id: Uuid; name: String; n: Int; }\n' "$i" "$i"
    done
  } > "$big"
  ( cd goodbql-tree-sitter && tree-sitter parse "$big" >/dev/null 2>&1 ) \
    && echo "  ✓ parsed large generated file (2000 entities) without errors" \
    || fail "parse errors in large generated file"

  # Highlight query must stay valid against the grammar.
  ( cd goodbql-tree-sitter && tree-sitter query src/highlights.scm \
      "$GRAMMAR_DIR/fixtures/edge-cases.goql" >/dev/null 2>&1 ) \
    && echo "  ✓ highlights.scm query is valid against the grammar" \
    || fail "highlights.scm query failed to compile against the grammar"
else
  echo "• tree-sitter CLI not found — skipping parser-level fixture checks"
  echo "  (install with: npm i -g tree-sitter-cli, then re-run for full validation)"
fi

echo "GoodbQL grammar validation passed."
