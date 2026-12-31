#!/usr/bin/env python3
"""The table of an engine: what passed, failed and never ended, and the failures by cause.

    summary.py --results <folder> [--markdown <file>]

`--results` has the folders that `test-engines.yml` uploads, one for each part, named `<engine>__<part>__<repetition>`, with
`*.trx`, `measure.tsv` and `job.tsv`. A test that the part lists and that is in none of its results did not end before the
limit of the run: it is counted apart, so that every total is that of the suites.
"""

from __future__ import annotations

import argparse
import gzip
import re
import statistics
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path

NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"

# The message of PostgresEngine.Container.
NEEDS_CONTAINER = "Needs the container of PostgreSQL"

# The tests that start a PostgreSQL of their own, with other settings or another version. They pass on every engine, and
# say nothing of it.
OWN_SERVER = {
    "A_column_of_a_reference_in_the_key_is_not_the_one_converted",
    "A_filter_over_each_column_type_uses_the_index_of_the_column",
    "A_key_in_a_text_column_is_found_through_its_index",
    "A_key_is_a_UUID_of_version_7_of_PostgreSQL_18",
    "A_key_of_one_column_is_not_converted_to_meet_a_part_of_a_key",
    "A_member_whose_column_a_reference_in_the_key_shares_is_not_the_one_converted",
    "A_part_of_a_composite_reference_in_the_key_is_not_the_one_converted",
    "A_role_that_is_not_there_refuses_the_schema_before_anything_changes",
    "A_shared_column_held_by_a_part_of_the_key_is_not_the_one_converted",
    "An_item_of_a_map_of_entities_is_found_by_the_index_of_its_key",
    "Between_two_columns_the_one_outside_the_key_is_converted",
    "Filters_over_sized_members_use_their_indexes",
    "Only_the_children_of_the_page_are_read",
    "Only_the_elements_of_the_page_are_read",
    "Order_by_and_range_filters_on_text_follow_the_database",
    "PostgreSql_list_keep_joins_on_the_tenant_that_the_statistics_do_not_know",
    "The_connection_string_says_whether_it_is_encrypted",
    "The_role_is_asked_for_once_in_a_statement_that_reads_the_owner_and_its_items",
    "The_written_rows_are_not_compared_with_every_item_of_the_list",
}

# How `timeout` ends for a run that it cut.
CUT = ("124", "137")


# What the first run showed to be one cause under many messages, by a text that all of them have.
KNOWN = {
    "no longer holds the lock of the database": "ORM251: the session does not see its own advisory lock in pg_locks",
    "is not held by the policy of": "A role without rights is answered as a superuser: the session refuses to work",
    "join key image wider than": "0A000: gravity: a join key image wider than 16 words",
    "gravity: refused": "0A000: gravity: another shape of query that it does not run",
    "_not_null n NOT NULL": "NOT NULL constraints are listed in the catalog, as in PostgreSQL 18",
    "Expected to be equal to False, because": "A command that the policies do not allow is done",
    "TaskCanceledException": "No answer in time",
}


def cause(message: str) -> str:
    """The message without what changes from one test to the next: names, numbers and values."""
    for text, known in KNOWN.items():
        if text in message:
            return known
    state = re.search(r"\b([0-9A-Z]{5}): ([^\n]+)", message)
    text = state.group(0) if state else next((line for line in message.splitlines() if line.strip()), "no message")
    text = re.sub(r'"[^"]*"|\'[^\']*\'|`[^`]*`', "…", text)
    text = re.sub(r"\d+", "N", text) if not state else text[:5] + re.sub(r"\d+", "N", text[5:])
    return text.strip()[:140]


def read_trx(path: Path) -> list[tuple[str, str, float, str]]:
    """The name, the outcome, the seconds and the message of each test."""
    rows = []
    for item in ET.parse(path).getroot().iter(f"{NS}UnitTestResult"):
        hours, minutes, seconds = item.get("duration", "0:0:0").split(":")
        message = item.find(f"{NS}Output/{NS}ErrorInfo/{NS}Message")
        text = (message.text or "") if message is not None else ""
        spent = int(hours) * 3600 + int(minutes) * 60 + float(seconds)
        rows.append((item.get("testName", ""), item.get("outcome", ""), spent, text))
    return rows


def read_output(path: Path) -> list[tuple[str, str, float, str]]:
    """The same from what the run wrote as it went, for one that was cut and has no results."""
    rows: list[tuple[str, str, float, str]] = []
    with gzip.open(path, "rt", encoding="utf-8", errors="replace") as file:
        for line in file:
            ended = re.match(r"(passed|failed|skipped) (.*) \(([^()]*\ds?)\)$", line.rstrip())
            if ended:
                rows.append((ended[2], ended[1].capitalize(), 0.0, ""))
            elif rows and rows[-1][1] == "Failed" and len(rows[-1][3]) < 2000 and line.startswith("  "):
                rows[-1] = (*rows[-1][:3], rows[-1][3] + line)
    return rows


def read_pairs(path: Path) -> dict[str, str]:
    if not path.exists():
        return {}
    return dict(line.split("\t", 1) for line in path.read_text(encoding="utf-8").splitlines() if "\t" in line)


def share_of_the_same_tests(run: dict, container: dict | None) -> str:
    """How long the tests that passed on both took, next to the container. A test that fails ends early, so the time of a
    whole suite flatters an engine that fails many."""
    if container is None:
        return "—"
    reference = {name: spent for name, result, spent, _ in container["rows"] if result == "Passed"}
    both = [
        (spent, reference[name])
        for name, result, spent, _ in run["rows"]
        if result == "Passed" and name in reference and "(sqlite" not in name.lower() and name.split("(")[0] not in OWN_SERVER
    ]
    return f"{100 * sum(pair[0] for pair in both) / sum(pair[1] for pair in both):.0f}" if both else "—"


def times(values: list[float]) -> str:
    if not values:
        return "—"
    middle = statistics.median(values)
    return f"{middle:.0f}" if len(values) == 1 else f"{middle:.0f} ({min(values):.0f} to {max(values):.0f})"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--results", required=True)
    parser.add_argument("--markdown")
    args = parser.parse_args()

    runs: dict[tuple[str, str], list[dict]] = defaultdict(list)
    for folder in sorted(Path(args.results).iterdir()):
        if folder.name.count("__") != 2:
            continue
        engine, part, repetition = folder.name.split("__")
        rows = [row for trx in sorted(folder.rglob("*.trx")) for row in read_trx(trx)]
        output = folder / "output.txt.gz"
        if not rows and output.exists():
            rows = read_output(output)
        runs[(part, engine)].append(
            {"repetition": repetition, "rows": rows, **read_pairs(folder / "measure.tsv"), **read_pairs(folder / "job.tsv")}
        )

    lines = ["## Time and outcome", ""]
    lines += [
        "The median and the range of the repetitions, and the outcomes of the first. `Tests` and `others` are the seconds of processor of the process of the",
        "tests with its children, and of everything else on the machine, which is the server and Docker.",
        "",
    ]
    lines += ["| Part | Engine | Runs | Suites, s | Cores busy, % | Tests, CPU s | Others, CPU s | Of the same tests, % | Tests | SQLite | Own server | Passed | Failed | Need the container | Not ended |"]
    lines += ["| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"]
    whole = {part: len(runs[(part, "container")][0]["rows"]) for part, engine in runs if engine == "container"}
    causes: dict[str, Counter[str]] = defaultdict(Counter)
    examples: dict[tuple[str, str], str] = {}
    sums: dict[str, Counter[str]] = defaultdict(Counter)

    for (part, engine), repeated in sorted(runs.items()):
        first = repeated[0]
        outcome: Counter[str] = Counter()
        for name, result, _, message in first["rows"]:
            if name.split("(")[0] in OWN_SERVER:
                outcome["own"] += 1
            elif "(sqlite" in name.lower():
                outcome["sqlite"] += 1
            elif result == "Passed":
                outcome["passed"] += 1
            elif first.get("exit") in CUT and "TaskCanceledException: A task was canceled" in message[:200]:
                continue
            elif NEEDS_CONTAINER in message:
                outcome["container"] += 1
            else:
                outcome["failed"] += 1
                why = cause(message)
                causes[engine][why] += 1
                examples.setdefault((engine, why), f"{name}: {' '.join(message.split())[:300]}")
        # `--list-tests` does not look at the filter, so the tests of a part are those that the container ran.
        expected = max(whole.get(part, 0), len(first["rows"]))
        outcome["cut"] = max(0, expected - outcome.total())
        outcome["tests"] = expected
        sums[engine].update(outcome)
        same = share_of_the_same_tests(first, runs.get((part, "container"), [None])[0])
        suites, busy, own, other = (
            times([float(run[what]) for run in repeated if what in run]) for what in ("suites", "busy", "own", "other")
        )
        lines.append(
            f"| {part} | {engine} | {len(repeated)} | {suites} | {busy} | {own} | {other} | {same} | {expected} "
            f"| {outcome['sqlite']} | {outcome['own']} | {outcome['passed']} "
            f"| {outcome['failed']} | {outcome['container']} | {outcome['cut']} |"
        )

    lines += ["", "| Engine | Tests | SQLite | Own server | Passed | Failed | Need the container | Not ended |", "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"]
    for engine, total in sorted(sums.items()):
        lines.append(
            f"| {engine} | {total['tests']} | {total['sqlite']} | {total['own']} | {total['passed']} "
            f"| {total['failed']} | {total['container']} | {total['cut']} |"
        )

    measured: dict[str, dict[str, list[float]]] = defaultdict(lambda: defaultdict(list))
    for (_, engine), repeated in runs.items():
        for run in repeated:
            for what, value in run.items():
                if what.endswith(", ms"):
                    measured[engine][what].append(float(value))
    lines += ["", "## The server, ms", "", "| Engine | What | Median (range) |", "| --- | --- | ---: |"]
    for engine, rows in sorted(measured.items()):
        lines += [f"| {engine} | {what[:-4]} | {times(values)} |" for what, values in sorted(rows.items())]

    for engine, counted in sorted(causes.items()):
        lines += ["", f"## Failures of {engine}", "", "| Tests | Cause | Example |", "| ---: | --- | --- |"]
        for why, count in counted.most_common(40):
            example = examples[(engine, why)].replace("|", "\\|")
            lines.append(f"| {count} | {why.replace('|', chr(92) + '|')} | {example} |")

    text = "\n".join(lines) + "\n"
    print(text)
    if args.markdown:
        with open(args.markdown, "a", encoding="utf-8") as file:
            file.write(text)


if __name__ == "__main__":
    main()
