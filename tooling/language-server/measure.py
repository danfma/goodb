"""Measures what the limits of specs/039 are about, on the published executable.

    dotnet publish src/Goodb.LanguageServer -c Release -r <rid> -o /tmp/server
    python3 -I tooling/language-server/measure.py /tmp/server/goodb-language-server

It reads the schemas of the repository and writes only to a temporary folder.
"""

import json
import os
import pathlib
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

REPOSITORY = pathlib.Path(__file__).resolve().parents[2]
CONFORMANCE = REPOSITORY / "tests" / "Goodb.Providers.ConformanceTests"
ROUNDS = 20
STARTS = 20

# The limits of specs/039.
MOST_INITIALIZE_MS = 50
MOST_EDIT_MS = 100
MOST_BYTES = 10 * 1024 * 1024


class Server:
    def __init__(self, executable):
        self.process = subprocess.Popen([executable], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.requests = 0

    def send(self, message):
        body = json.dumps({"jsonrpc": "2.0", **message}).encode()
        self.process.stdin.write(b"Content-Length: %d\r\n\r\n%s" % (len(body), body))
        self.process.stdin.flush()

    def receive(self):
        length = 0
        while (line := self.process.stdout.readline().strip()):
            if line.startswith(b"Content-Length:"):
                length = int(line.split(b":")[1])
        return json.loads(self.process.stdout.read(length))

    def request(self, method, params):
        self.requests += 1
        self.send({"id": self.requests, "method": method, "params": params})
        while (answer := self.receive()).get("id") != self.requests:
            pass
        assert "error" not in answer, answer
        return answer.get("result")

    def notify(self, method, params):
        self.send({"method": method, "params": params})

    def diagnosed(self, uri, version):
        """Waits for what is said of a version of a document."""
        while True:
            told = self.receive().get("params", {})
            if told.get("uri") == uri and told.get("version") == version:
                return told["diagnostics"]

    def leave(self):
        self.request("shutdown", None)
        self.notify("exit", None)
        self.process.wait()


def start(executable):
    began = time.perf_counter()
    server = Server(executable)
    server.request("initialize", {"capabilities": {}})
    milliseconds = (time.perf_counter() - began) * 1000
    server.notify("initialized", {})
    return server, milliseconds


def edits(executable, path, marker):
    """Opens a file, then breaks the line of the marker and mends it, again and again."""
    text = path.read_text()
    offset = text.index(marker) + len(marker)
    position = {"line": text.count("\n", 0, offset), "character": offset - text.rfind("\n", 0, offset) - 1}
    broken = {"start": position, "end": {**position, "character": position["character"] + 2}}
    uri = path.as_uri()
    server, _ = start(executable)
    began = time.perf_counter()
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    assert not server.diagnosed(uri, 1), "the file has problems as it is"
    opening = (time.perf_counter() - began) * 1000
    times = []

    for version in range(2, 2 * ROUNDS + 2):
        breaks = version % 2 == 0
        change = {"range": {"start": position, "end": position} if breaks else broken, "text": "* " if breaks else ""}
        began = time.perf_counter()
        server.notify("textDocument/didChange",
                      {"textDocument": {"uri": uri, "version": version}, "contentChanges": [change]})
        said = server.diagnosed(uri, version)
        times.append((time.perf_counter() - began) * 1000)
        assert bool(said) == breaks, said

    server.leave()
    return opening, times[::2]


def tokens(executable, path):
    """Opens a file and asks for its tokens again and again, once it is analyzed."""
    text = path.read_text()
    uri = path.as_uri()
    server, _ = start(executable)
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    assert not server.diagnosed(uri, 1), "the file has problems as it is"
    times = []

    for _ in range(ROUNDS):
        began = time.perf_counter()
        data = server.request("textDocument/semanticTokens/full", {"textDocument": {"uri": uri}})["data"]
        times.append((time.perf_counter() - began) * 1000)

    server.leave()
    print(f"tokens of {path.name} ({text.count(chr(10))} lines, {len(data) // 5} tokens): "
          f"median {statistics.median(times):.1f} ms, worst of {len(times)} {max(times):.1f} ms")


def saves(executable, path):
    """Says that the open file was saved, and waits until what follows from reading it is answered."""
    text = path.read_text()
    uri = path.as_uri()
    server, _ = start(executable)
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    assert not server.diagnosed(uri, 1), "the file has problems as it is"
    times = []

    for _ in range(ROUNDS):
        began = time.perf_counter()
        server.notify("workspace/didChangeWatchedFiles", {"changes": [{"uri": uri, "type": 2}]})
        server.request("textDocument/semanticTokens/full", {"textDocument": {"uri": uri}})
        times.append((time.perf_counter() - began) * 1000)

    server.leave()
    print(f"a save of {path.name}, until the tokens that follow it: median {statistics.median(times):.1f} ms, "
          f"worst of {len(times)} {max(times):.1f} ms")


def report(name, opening, times):
    """Prints what was measured, and returns the median of the edits."""
    median = statistics.median(times)
    print(f"{name}: open {opening:.0f} ms; edit until its problem, median {median:.0f} ms, "
          f"worst of {len(times)} {max(times):.0f} ms")
    return median


def conformance(folder):
    """The GoodbQL of the conformance tests, in a project of the same name."""
    for source in CONFORMANCE.rglob("*.goql"):
        relative = source.relative_to(CONFORMANCE)
        if relative.parts[0] not in ("bin", "obj"):
            (folder / relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, folder / relative)
    (folder / f"{CONFORMANCE.name}.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk" />')
    return sorted(folder.rglob("*.goql"))


def many_entities(folder, count):
    entities = "".join(f"entity Thing{n} {{\n  id: Uuid @primary;\n  name: String;\n}}\n" for n in range(count))
    unit = "query one(id: Uuid) {\n  from t in Thing5\n  where t.id == id\n  select t\n}\n"
    (folder / "Things.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk" />')
    path = folder / "things.goql"
    path.write_text(f"module things;\n\n{entities}\n{unit}")
    return path


def main():
    executable = os.path.abspath(sys.argv[1])
    starts = []
    for _ in range(STARTS):
        server, milliseconds = start(executable)
        starts.append(milliseconds)
        server.leave()

    size = os.path.getsize(executable)
    print(f"size: {size:,} bytes")
    print(f"initialize: median {statistics.median(starts):.1f} ms of {STARTS} starts")

    with tempfile.TemporaryDirectory() as work:
        folder = pathlib.Path(work).resolve()
        (folder / "conformance").mkdir()
        (folder / "things").mkdir()
        files = conformance(folder / "conformance")
        unit = next(x for x in files if "\n  where " in x.read_text() and "==" in x.read_text())
        of_unit = report(f"{len(files)} files of the conformance tests, a unit", *edits(executable, unit, "== "))
        entity = next(x for x in files if "id: Uuid @primary" in x.read_text())
        of_entity = report(f"{len(files)} files of the conformance tests, an entity",
                           *edits(executable, entity, "id: "))
        tokens(executable, max(files, key=lambda x: x.stat().st_size))
        saves(executable, unit)
        things = many_entities(folder / "things", 1_000)
        report("one file with 1,000 entities, the unit", *edits(executable, things, "t.id == "))
        report("one file with 1,000 entities, an entity", *edits(executable, things, "name: "))
        tokens(executable, things)

    exceeded = [name for name, is_over in (
        ("initialize", statistics.median(starts) > MOST_INITIALIZE_MS),
        ("an edit of the conformance tests", max(of_unit, of_entity) > MOST_EDIT_MS),
        ("the size", size > MOST_BYTES),
    ) if is_over]

    if exceeded:
        sys.exit("over the limit: " + ", ".join(exceeded))


if __name__ == "__main__":
    main()
