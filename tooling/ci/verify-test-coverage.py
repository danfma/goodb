#!/usr/bin/env python3
"""Verify that every discovered test ran and passed across all CI shards and Npgsql versions.

Reads the discovery manifest produced by `discover-tests.py` and the `.trx` files
uploaded by every test job named `<npgsql-version>__<Project>__<shard>.trx`.
Fails loudly if:
  - any test project in Goodb.slnx is missing;
  - any test was skipped, failed, or did not run (e.g. a shard filter forgot a class);
  - any test ran twice across shards (overlapping filters);
  - any PostgreSQL test project was missed on any extra Npgsql version.
"""

from __future__ import annotations

import argparse
import json
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path

from canonical_names import canonical_name, readable_name

TRX_NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--expected", required=True, help="Path to expected-tests.json")
    parser.add_argument("--results-dir", required=True, help="Root directory containing TRX files")
    parser.add_argument("--default-npgsql", required=True, help="Default Npgsql version")
    parser.add_argument(
        "--extra-npgsql",
        default="",
        help="Comma-separated extra Npgsql versions for PostgreSQL test projects",
    )
    parser.add_argument("--summary-file", default="", help="Optional markdown summary output path")
    return parser.parse_args()


def parse_trx(trx_path: Path) -> tuple[list[tuple[str, str, str]], int | None]:
    """Return list of (testId, testName, outcome) and counters.total (or None if missing)."""
    tree = ET.parse(trx_path)
    root = tree.getroot()

    results: list[tuple[str, str, str]] = []
    results_elem = root.find(f"{TRX_NS}Results")
    if results_elem is not None:
        for item in results_elem.findall(f"{TRX_NS}UnitTestResult"):
            test_id = item.attrib.get("testId", "")
            test_name = item.attrib.get("testName", "")
            outcome = item.attrib.get("outcome", "")
            results.append((test_id, test_name, outcome))

    counters_elem = root.find(f"{TRX_NS}ResultSummary/{TRX_NS}Counters")
    raw_total = counters_elem.attrib.get("total") if counters_elem is not None else None
    counters_total = int(raw_total) if raw_total is not None else None
    return results, counters_total


def index_trx_files(results_dir: Path, valid_versions: set[str]) -> tuple[dict[tuple[str, str], list[Path]], list[str]]:
    grouped: dict[tuple[str, str], list[Path]] = defaultdict(list)
    errors: list[str] = []

    for trx_path in sorted(results_dir.rglob("*.trx")):
        parts = trx_path.stem.split("__")
        if len(parts) != 3 or not all(parts):
            errors.append(
                f"TRX filename must be '<npgsql>__<Project>__<shard>.trx', got '{trx_path.name}'"
            )
            continue

        version, project, _shard = parts
        if version not in valid_versions:
            errors.append(
                f"TRX file has unexpected Npgsql version '{version}': {trx_path.name}"
            )
            continue

        grouped[(version, project)].append(trx_path)

    return grouped, errors


def format_sample(counter: Counter[str], names: dict[str, str], limit: int = 15) -> str:
    """Show canonical names as they were first written."""
    items = sorted(counter.items())
    shown = [
        f"{readable_name(names[key])} (x{cnt})" if cnt > 1 else readable_name(names[key])
        for key, cnt in items[:limit]
    ]
    if len(items) > limit:
        shown.append(f"... (+{len(items) - limit} more distinct test names)")
    return "; ".join(shown)


def main() -> int:
    args = parse_args()
    manifest = json.loads(Path(args.expected).read_text(encoding="utf-8"))
    expected_projects: dict[str, dict[str, object]] = manifest["projects"]

    default_ver = args.default_npgsql.strip()
    extra_vers = [v.strip() for v in args.extra_npgsql.split(",") if v.strip()]
    all_versions = [default_ver, *extra_vers]
    valid_versions = set(all_versions)

    grouped, errors = index_trx_files(Path(args.results_dir), valid_versions)

    for (ver, proj), paths in sorted(grouped.items()):
        if proj not in expected_projects:
            errors.append(
                f"TRX uploaded for unknown project '{proj}' (Npgsql {ver}): {[p.name for p in paths]}"
            )

    # Track counts for the summary table: counts[(project, version)] = passed_count
    counts: dict[tuple[str, str], int | None] = {}

    for ver in all_versions:
        is_default = ver == default_ver
        for project, meta in sorted(expected_projects.items()):
            reaches_pg = bool(meta["reaches_postgres"])
            required = is_default or reaches_pg

            trx_paths = grouped.get((ver, project), [])
            if not required:
                if trx_paths:
                    errors.append(
                        f"Unexpected TRX for non-PostgreSQL project '{project}' on Npgsql {ver}"
                    )
                counts[(project, ver)] = None
                continue

            if not trx_paths:
                errors.append(
                    f"MISSING PROJECT: '{project}' produced no TRX files on Npgsql {ver} "
                    f"(expected {meta['count']} tests)"
                )
                counts[(project, ver)] = 0
                continue

            # Canonical name -> the name as written, the one of the manifest first.
            names: dict[str, str] = {}
            expected_names: Counter[str] = Counter()
            for name in meta["tests"]:  # type: ignore[attr-defined]
                key = canonical_name(name)
                names.setdefault(key, name)
                expected_names[key] += 1
            seen_ids: dict[str, str] = {}
            duplicate_ids: list[str] = []
            non_passed: list[str] = []
            ran_names: Counter[str] = Counter()
            passed_count = 0

            for trx_path in trx_paths:
                entries, counters_total = parse_trx(trx_path)
                if counters_total is None:
                    errors.append(
                        f"TRX integrity error in {trx_path}: missing ResultSummary/Counters/@total"
                    )
                elif len(entries) != counters_total:
                    errors.append(
                        f"TRX integrity error in {trx_path}: Counters total={counters_total}, "
                        f"but found {len(entries)} UnitTestResult elements"
                    )
                for test_id, test_name, outcome in entries:
                    if outcome != "Passed":
                        non_passed.append(f"{readable_name(test_name)} ({outcome})")
                    if test_id in seen_ids:
                        duplicate_ids.append(
                            f"{readable_name(test_name)} "
                            f"(in {seen_ids[test_id]} and {trx_path.name})"
                        )
                    else:
                        seen_ids[test_id] = trx_path.name
                        key = canonical_name(test_name)
                        names.setdefault(key, test_name)
                        ran_names[key] += 1
                        if outcome == "Passed":
                            passed_count += 1

            counts[(project, ver)] = passed_count

            if non_passed:
                sample = "; ".join(non_passed[:15])
                errors.append(
                    f"NON-PASSING TESTS in '{project}' (Npgsql {ver}): {len(non_passed)} -> {sample}"
                )

            if duplicate_ids:
                sample = "; ".join(duplicate_ids[:15])
                errors.append(
                    f"DUPLICATE TESTS across shards in '{project}' (Npgsql {ver}): "
                    f"{len(duplicate_ids)} -> {sample}"
                )

            missing = expected_names - ran_names
            if missing:
                errors.append(
                    f"MISSING TESTS in '{project}' (Npgsql {ver}): "
                    f"expected {sum(expected_names.values())}, ran {sum(ran_names.values())}, "
                    f"missing {sum(missing.values())} -> {format_sample(missing, names)}"
                )

            unexpected = ran_names - expected_names
            if unexpected:
                errors.append(
                    f"UNEXPECTED TESTS in '{project}' (Npgsql {ver}): "
                    f"{sum(unexpected.values())} -> {format_sample(unexpected, names)}"
                )

    # Render summary table
    headers = ["Project", "Expected", *[f"Npgsql {v}" for v in all_versions]]
    lines = [
        "### Test coverage verification",
        "",
        "| " + " | ".join(headers) + " |",
        "|---|---:|" + "---:|" * len(all_versions),
    ]
    totals_expected = 0
    totals_ver = {v: 0 for v in all_versions}
    for project, meta in sorted(expected_projects.items()):
        exp = int(meta["count"])  # type: ignore[arg-type]
        totals_expected += exp
        row = [f"`{project}`", str(exp)]
        for v in all_versions:
            val = counts[(project, v)]
            if val is None:
                row.append("—")
            else:
                totals_ver[v] += val
                row.append(str(val))
        lines.append("| " + " | ".join(row) + " |")

    total_row = ["**Total**", f"**{totals_expected}**", *[f"**{totals_ver[v]}**" for v in all_versions]]
    lines.append("| " + " | ".join(total_row) + " |")
    summary = "\n".join(lines) + "\n"

    print(summary)
    if args.summary_file:
        with open(args.summary_file, "a", encoding="utf-8") as fh:
            fh.write("\n" + summary)

    if errors:
        print(f"FAILED: {len(errors)} test coverage violation(s):", file=sys.stderr)
        for err in errors:
            print(f"  - {err}", file=sys.stderr)
        return 1

    print("OK: Every discovered test ran and passed with zero omissions and zero duplicates.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
