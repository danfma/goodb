"""Measures what the limits of specs/039 are about, on the published executable.

    dotnet publish src/Goodb.LanguageServer -c Release -r <rid> -o /tmp/server
    python3 -I tooling/language-server/measure.py /tmp/server/goodb-language-server

It reads the schemas of the repository and writes only to a temporary folder.
"""

import json
import math
import os
import pathlib
import re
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
MOST_ANSWER_MS = 20
MOST_REFERENCES_MS = 50
# Of the 95th percentile.
MOST_COMPLETION_MS = 30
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


def asks(executable, path, what, pattern):
    """Asks for the definition and the hover of what the pattern finds, each right after an edit is diagnosed."""
    text = path.read_text()
    offset = re.search(pattern, text).start(1)
    position = {"line": text.count("\n", 0, offset), "character": offset - text.rfind("\n", 0, offset) - 1}
    uri = path.as_uri()
    server, _ = start(executable)
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    server.diagnosed(uri, 1)
    end = {"line": text.count("\n"), "character": len(text) - text.rfind("\n") - 1}
    times = {"definition": [], "hover": []}
    version = 1

    for _ in range(ROUNDS):
        for method, taken in times.items():
            version += 1
            server.notify("textDocument/didChange", {"textDocument": {"uri": uri, "version": version},
                          "contentChanges": [{"range": {"start": end, "end": end}, "text": " "}]})
            server.diagnosed(uri, version)
            end = {**end, "character": end["character"] + 1}
            began = time.perf_counter()
            answer = server.request(f"textDocument/{method}", {"textDocument": {"uri": uri}, "position": position})
            taken.append((time.perf_counter() - began) * 1000)
            assert answer, f"no {method} of the {what} in {path.name}"

    server.leave()

    for method, taken in times.items():
        print(f"{method} of {what} in {path.name}: median {statistics.median(taken):.1f} ms, "
              f"worst of {len(taken)} {max(taken):.1f} ms")

    return max(statistics.median(x) for x in times.values())


def refers(executable, path, pattern):
    """Asks for references, highlights and symbols at what the pattern finds, and returns the worst of their medians."""
    text = path.read_text()
    offset = re.search(pattern, text).start(1)
    position = {"line": text.count("\n", 0, offset), "character": offset - text.rfind("\n", 0, offset) - 1}
    uri = path.as_uri()
    server, _ = start(executable)
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    server.diagnosed(uri, 1)
    medians = []

    for method in ("references", "documentHighlight", "documentSymbol"):
        times = []

        for _ in range(ROUNDS):
            began = time.perf_counter()
            answer = server.request(f"textDocument/{method}", {"textDocument": {"uri": uri}, "position": position,
                                                               "context": {"includeDeclaration": True}})
            times.append((time.perf_counter() - began) * 1000)
            assert answer, f"no {method} at {pattern} in {path.name}"

        medians.append(statistics.median(times))
        print(f"{method} at {pattern} in {path.name}: median {medians[-1]:.1f} ms, "
              f"worst of {len(times)} {max(times):.1f} ms, {len(answer)} items")

    server.leave()
    return max(medians)


def completes(executable, path, pattern):
    """Asks what may be written at what the pattern finds, right after each edit, and returns the times."""
    text = path.read_text()
    offset = re.search(pattern, text).start(1)
    position = {"line": text.count("\n", 0, offset), "character": offset - text.rfind("\n", 0, offset) - 1}
    uri = path.as_uri()
    server, _ = start(executable)
    server.notify("textDocument/didOpen",
                  {"textDocument": {"uri": uri, "languageId": "goodbql", "version": 1, "text": text}})
    server.diagnosed(uri, 1)
    end = {"line": text.count("\n"), "character": len(text) - text.rfind("\n") - 1}
    times = []

    for version in range(2, ROUNDS + 2):
        began = time.perf_counter()
        server.notify("textDocument/didChange", {"textDocument": {"uri": uri, "version": version},
                      "contentChanges": [{"range": {"start": end, "end": end}, "text": " "}]})
        answer = server.request("textDocument/completion", {"textDocument": {"uri": uri}, "position": position})
        times.append((time.perf_counter() - began) * 1000)
        end = {**end, "character": end["character"] + 1}
        assert answer["items"], f"nothing is offered at {pattern} in {path.name}"

    server.leave()
    print(f"completion at {pattern} in {path.name}: median {statistics.median(times):.1f} ms, "
          f"worst of {len(times)} {max(times):.1f} ms")
    return times


def percentile(times, share):
    return sorted(times)[max(0, math.ceil(share * len(times)) - 1)]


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
    (folder / f"{CONFORMANCE.name}.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>')
    return sorted(folder.rglob("*.goql"))


def many_entities(folder, count):
    entities = "".join(f"entity Thing{n} {{\n  id: Uuid @primary;\n  name: String;\n}}\n" for n in range(count))
    unit = "query one(id: Uuid) {\n  from t in Thing5\n  where t.id == id\n  select t\n}\n"
    (folder / "Things.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>')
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
        largest = max(files, key=lambda x: x.stat().st_size)
        answers = max(
            asks(executable, unit, "an entity", r"\bin ([A-Z]\w*)"),
            asks(executable, unit, "a unit", r"\b(?:query|mutation) (\w+)"),
            asks(executable, largest, "a member", r"\b[a-z]\.(\w+)"),
        )
        references = max(refers(executable, unit, r"\bin ([A-Z]\w*)"),
                         refers(executable, largest, r"\b[a-z]\.(\w+)"))
        completions = [
            *completes(executable, unit, r"\bin ([A-Z]\w*)"),
            *completes(executable, unit, r"\bwhere (\w)"),
            *completes(executable, largest, r"\b[a-z]\.(\w+)"),
            *completes(executable, largest, r"\bselect (\w)"),
            *completes(executable, entity, r"\bid: (\w+)"),
            *completes(executable, entity, r"@(\w+)"),
        ]
        completion = percentile(completions, 0.95)
        print(f"completion right after an edit: 95th percentile of {len(completions)} {completion:.1f} ms")
        things = many_entities(folder / "things", 1_000)
        report("one file with 1,000 entities, the unit", *edits(executable, things, "t.id == "))
        report("one file with 1,000 entities, an entity", *edits(executable, things, "name: "))
        tokens(executable, things)

    exceeded = [name for name, is_over in (
        ("initialize", statistics.median(starts) > MOST_INITIALIZE_MS),
        ("an edit of the conformance tests", max(of_unit, of_entity) > MOST_EDIT_MS),
        ("a definition or a hover", answers > MOST_ANSWER_MS),
        ("references, highlights or symbols", references > MOST_REFERENCES_MS),
        ("a completion", completion > MOST_COMPLETION_MS),
        ("the size", size > MOST_BYTES),
    ) if is_over]

    if exceeded:
        sys.exit("over the limit: " + ", ".join(exceeded))


if __name__ == "__main__":
    main()
