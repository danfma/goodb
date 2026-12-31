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

run_with_python() {
  local python_bin=
  local candidate
  for candidate in python python3; do
    if command -v "$candidate" >/dev/null 2>&1 &&
      "$candidate" -c 'import sys; sys.exit(0 if sys.version_info[0] >= 3 else 1)' >/dev/null 2>&1; then
      python_bin=$candidate
      break
    fi
  done
  [[ -n $python_bin ]] || {
    echo "FAILED: Python 3 is needed to run smoke.sh on Windows" >&2
    exit 1
  }

  local -a cmd=("$@")
  if command -v cygpath >/dev/null 2>&1; then
    local i
    for i in "${!cmd[@]}"; do
      if [[ -e ${cmd[$i]} ]]; then
        cmd[$i]=$(cygpath -w "${cmd[$i]}")
      fi
    done
  fi

  "$python_bin" - "${cmd[@]}" <<'PY'
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import threading

work = pathlib.Path(tempfile.mkdtemp(prefix="goodb-smoke.")).resolve()
proc = None

def fail(message: str) -> None:
    print(f"FAILED: {message}", file=sys.stderr)
    sys.exit(1)

try:
    project = work / "project"
    project.mkdir()
    (project / "Smoke.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>\n', encoding="utf-8")
    app = project / "app.goql"
    source = "module app;\n\nentity User {\n  id: Int @primary;\n  boss: Nobody;\n}\n"
    app.write_text(source, encoding="utf-8")
    uri = app.resolve().as_uri()

    proc = subprocess.Popen(
        sys.argv[1:],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
    )
    assert proc.stdin is not None and proc.stdout is not None

    def send(payload: dict) -> None:
        raw = json.dumps(payload, separators=(",", ":")).encode("utf-8")
        header = f"Content-Length: {len(raw)}\r\n\r\n".encode("ascii")
        try:
            proc.stdin.write(header + raw)
            proc.stdin.flush()
        except BrokenPipeError:
            fail("the server is gone")

    def receive(timeout: float = 60.0) -> str:
        result: list[str] = []
        error: list[str] = []

        def reader() -> None:
            length = None
            while True:
                line = proc.stdout.readline()
                if not line:
                    error.append("the server said nothing")
                    return
                line = line.rstrip(b"\r\n")
                if not line:
                    break
                if line.startswith(b"Content-Length: "):
                    length = int(line.split(b": ", 1)[1])
            if length is None:
                error.append("the server said nothing")
                return
            body = proc.stdout.read(length)
            if len(body) != length:
                error.append("a message was cut")
                return
            result.append(body.decode("utf-8"))

        thread = threading.Thread(target=reader, daemon=True)
        thread.start()
        thread.join(timeout)
        if thread.is_alive():
            fail("the server did not answer in time")
        if error:
            fail(error[0])
        return result[0]

    def expect(needle: str) -> str:
        last = ""
        for _ in range(10):
            last = receive()
            if needle in last:
                return last
        fail(f"no message with {needle} among 10; the last one: {last}")
        return ""

    send({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"capabilities": {}}})
    expect('"serverInfo":{"name":"goodb-language-server","version":"')
    send({"jsonrpc": "2.0", "method": "initialized", "params": {}})
    send(
        {
            "jsonrpc": "2.0",
            "method": "textDocument/didOpen",
            "params": {
                "textDocument": {
                    "uri": uri,
                    "languageId": "goodbql",
                    "version": 1,
                    "text": source,
                }
            },
        }
    )
    body = expect("Nobody")
    if '"method":"textDocument/publishDiagnostics"' not in body or '"code":"ORM' not in body:
        fail(f"the problem was not published: {body}")

    at = {"textDocument": {"uri": uri}, "position": {"line": 3, "character": 2}}
    send({"jsonrpc": "2.0", "id": 2, "method": "textDocument/definition", "params": at})
    body = expect('"id":2')
    if '"start":{"line":3,"character":2}' not in body:
        fail(f"the definition was not found: {body}")

    send({"jsonrpc": "2.0", "id": 3, "method": "textDocument/hover", "params": at})
    body = expect('"id":3')
    if "id: Int @primary;" not in body or "app.user" not in body:
        fail(f"the hover says nothing: {body}")

    at_type = {"textDocument": {"uri": uri}, "position": {"line": 4, "character": 10}}
    send({"jsonrpc": "2.0", "id": 4, "method": "textDocument/completion", "params": at_type})
    body = expect('"id":4')
    if '"label":"User"' not in body or '"label":"String"' not in body:
        fail(f"the completion offers nothing: {body}")

    at_refs = {
        "textDocument": {"uri": uri},
        "position": {"line": 3, "character": 2},
        "context": {"includeDeclaration": True},
    }
    send({"jsonrpc": "2.0", "id": 5, "method": "textDocument/references", "params": at_refs})
    body = expect('"id":5')
    if '"start":{"line":3,"character":2}' not in body:
        fail(f"no reference was found: {body}")

    send({"jsonrpc": "2.0", "id": 6, "method": "textDocument/documentHighlight", "params": at_refs})
    body = expect('"id":6')
    if '"kind":1' not in body:
        fail(f"nothing is highlighted: {body}")

    send(
        {
            "jsonrpc": "2.0",
            "id": 7,
            "method": "textDocument/documentSymbol",
            "params": {"textDocument": {"uri": uri}},
        }
    )
    body = expect('"id":7')
    if '"name":"User"' not in body or '"name":"boss"' not in body:
        fail(f"no symbol was listed: {body}")

    send({"jsonrpc": "2.0", "id": 8, "method": "shutdown"})
    expect('"id":8')
    send({"jsonrpc": "2.0", "method": "exit"})
    proc.stdin.close()

    try:
        code = proc.wait(timeout=60)
    except subprocess.TimeoutExpired:
        fail("the server did not end after exit")
    if code != 0:
        fail(f"the server ended with status {code}")
    proc = None
    print("The language server answers.")
finally:
    if proc is not None and proc.poll() is None:
        proc.kill()
        proc.wait()
    shutil.rmtree(work, ignore_errors=True)
PY
}

# Git Bash on Windows does not support mkfifo and maps POSIX paths instead of Windows file URIs.
if [[ ${GOODB_SMOKE_PYTHON:-} == 1 ]]; then
  run_with_python "$@"
  exit 0
fi

case "$(uname -s)" in
  MINGW* | MSYS* | CYGWIN*)
    run_with_python "$@"
    exit 0
    ;;
esac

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
echo '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>' >"$work/project/Smoke.csproj"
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
