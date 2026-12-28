#!/usr/bin/env bash
# Proves that a language server starts, answers `initialize`, publishes the problem of a broken file, answers a definition
# a hover, a completion, references, highlights and symbols, and ends when it is told to (specs/039). What a test of the sources cannot say: that the native executable, or the installed tool, runs.
#
# Usage: smoke.sh <command that starts the server>...
#   smoke.sh ./publish/goodb-language-server
#   smoke.sh dotnet tool run goodb-language-server   # from the folder of the tool manifest
set -euo pipefail

[[ $# -gt 0 ]] || {
  echo "usage: smoke.sh <command that starts the server>..." >&2
  exit 2
}

work=$(cd "$(mktemp -d "${TMPDIR:-/tmp}/goodb-smoke.XXXXXX")" && pwd -P)
server=

cleanup() {
  [[ -z $server ]] || kill "$server" 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT

fail() {
  echo "FAILED: $*" >&2
  exit 1
}

mkdir "$work/project"
echo '<Project Sdk="Microsoft.NET.Sdk" />' >"$work/project/Smoke.csproj"
uri=file://$work/project/app.goql
printf 'module app;\n\nentity User {\n  id: Int @primary;\n  boss: Nobody;\n}\n' >"$work/project/app.goql"

mkfifo "$work/in" "$work/out"
"$@" <"$work/in" >"$work/out" &
server=$!
exec 3>"$work/in" 4<"$work/out"

# A server that is gone is told of, not died of.
trap '' PIPE

# Both count bytes, not characters.
export LC_ALL=C

send() { printf 'Content-Length: %d\r\n\r\n%s' "${#1}" "$1" >&3 2>/dev/null || fail "the server is gone"; }

# receive: the body of the next message, in $body.
receive() {
  local line length=
  while IFS= read -r -t 60 line <&4; do
    line=${line%$'\r'}
    [[ -n $line ]] || break
    [[ $line != Content-Length:* ]] || length=${line#Content-Length: }
  done
  [[ -n $length ]] || fail "the server said nothing"
  # The delimiter is a NUL, which JSON does not have: the count alone ends the body.
  IFS= read -r -d '' -n "$length" -t 60 body <&4 || [[ ${#body} == "$length" ]] || fail "a message was cut"
}

# expect <text>: takes messages until one has it.
expect() {
  local taken
  for taken in 1 2 3 4 5 6 7 8 9 10; do
    receive
    [[ $body != *"$1"* ]] || return 0
  done
  fail "no message with $1 among $taken; the last one: $body"
}

send '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{}}}'
expect '"serverInfo":{"name":"goodb-language-server","version":"'
send '{"jsonrpc":"2.0","method":"initialized","params":{}}'
send "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"$uri\",\"languageId\":\"goodbql\",\"version\":1,\"text\":\"module app;\\n\\nentity User {\\n  id: Int @primary;\\n  boss: Nobody;\\n}\\n\"}}}"
expect 'Nobody'
[[ $body == *'"method":"textDocument/publishDiagnostics"'* && $body == *'"code":"ORM'* ]] ||
  fail "the problem was not published: $body"
# The name of the member 'id', which is its own declaration.
at="{\"textDocument\":{\"uri\":\"$uri\"},\"position\":{\"line\":3,\"character\":2}}"
send "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"textDocument/definition\",\"params\":$at}"
expect '"id":2'
[[ $body == *'"start":{"line":3,"character":2}'* ]] || fail "the definition was not found: $body"
send "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"textDocument/hover\",\"params\":$at}"
expect '"id":3'
[[ $body == *'id: Int @primary;'* && $body == *'app.user'* ]] || fail "the hover says nothing: $body"
# Where the type of 'boss' is written.
at="{\"textDocument\":{\"uri\":\"$uri\"},\"position\":{\"line\":4,\"character\":10}}"
send "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"textDocument/completion\",\"params\":$at}"
expect '"id":4'
[[ $body == *'"label":"User"'* && $body == *'"label":"String"'* ]] || fail "the completion offers nothing: $body"
# The member 'id' again, whose only place is its declaration.
at="{\"textDocument\":{\"uri\":\"$uri\"},\"position\":{\"line\":3,\"character\":2},\"context\":{\"includeDeclaration\":true}}"
send "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"textDocument/references\",\"params\":$at}"
expect '"id":5'
[[ $body == *'"start":{"line":3,"character":2}'* ]] || fail "no reference was found: $body"
send "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"textDocument/documentHighlight\",\"params\":$at}"
expect '"id":6'
[[ $body == *'"kind":1'* ]] || fail "nothing is highlighted: $body"
send "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"textDocument/documentSymbol\",\"params\":{\"textDocument\":{\"uri\":\"$uri\"}}}"
expect '"id":7'
[[ $body == *'"name":"User"'* && $body == *'"name":"boss"'* ]] || fail "no symbol was listed: $body"
send '{"jsonrpc":"2.0","id":8,"method":"shutdown"}'
expect '"id":8'
send '{"jsonrpc":"2.0","method":"exit"}'
exec 3>&-

wait "$server" || fail "the server ended with status $?"
server=
echo "The language server answers."
