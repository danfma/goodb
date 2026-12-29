#!/usr/bin/env python3
"""Discover every test in every TUnit test project of Goodb.slnx.

Parses the solution dynamically so a new test project cannot be forgotten by CI,
determines whether each project transitively reaches the PostgreSQL provider,
and records the exact multiset of test names reported by `--list-tests`.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

POSTGRES_MARKERS = {
    "Goodb.Provider.PostgreSql.csproj",
    "Goodb.Testing.PostgreSql.csproj",
}

SUMMARY_PATTERNS = (
    re.compile(r"Test discovery summary:\s*found\s*(\d+)\s*test\(s\)"),
    re.compile(r"Test discovery summary:\s*(\d+)\s*test\(s\)\s*found"),
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--solution", default="Goodb.slnx", help="Path to the .slnx file")
    parser.add_argument("--configuration", default="Release", help="Build configuration")
    parser.add_argument("--output", required=True, help="Output JSON manifest path")
    return parser.parse_args()


def load_solution_projects(solution_path: Path) -> list[Path]:
    tree = ET.parse(solution_path)
    root = tree.getroot()
    projects: list[Path] = []
    for elem in root.iter("Project"):
        raw = elem.attrib.get("Path")
        if raw:
            projects.append((solution_path.parent / raw.replace("\\", "/")).resolve())
    return projects


def collect_project_references(csproj: Path, seen: set[Path] | None = None) -> set[Path]:
    if seen is None:
        seen = set()
    resolved = csproj.resolve()
    if resolved in seen or not resolved.is_file():
        return seen
    seen.add(resolved)
    tree = ET.parse(resolved)
    for elem in tree.iter():
        if elem.tag.endswith("ProjectReference"):
            include = elem.attrib.get("Include")
            if include:
                target = (resolved.parent / include.replace("\\", "/")).resolve()
                collect_project_references(target, seen)
    return seen


def find_test_binary(csproj: Path, configuration: str) -> Path:
    """The program that the build left, whatever its target framework: it must have left exactly one."""
    pattern = f"{configuration}/*/{csproj.stem}"
    found = [path for path in (csproj.parent / "bin").glob(pattern) if path.is_file()]
    if len(found) != 1:
        raise FileNotFoundError(
            f"Expected one built test binary at {csproj.parent / 'bin' / pattern}, found {len(found)}"
        )
    return found[0]


def is_test_project(csproj_text: str) -> bool:
    return bool(
        re.search(
            r"<TestingPlatformDotnetTestSupport>\s*true\s*</TestingPlatformDotnetTestSupport>",
            csproj_text,
            re.IGNORECASE,
        )
    )


def reaches_postgres(csproj: Path, csproj_text: str) -> bool:
    if re.search(r'<PackageReference\s+Include="Npgsql"', csproj_text):
        return True
    refs = collect_project_references(csproj)
    return any(ref.name in POSTGRES_MARKERS for ref in refs)


def discover_project_tests(csproj: Path, csproj_text: str, configuration: str) -> list[str]:
    name = csproj.stem
    binary = find_test_binary(csproj, configuration)

    cmd = [str(binary), "--list-tests", "--disable-logo", "--no-ansi"]
    if "--ignore-exit-code 8" in csproj_text:
        cmd.extend(["--ignore-exit-code", "8"])

    env = dict(os.environ)
    env["LANG"] = "C.UTF-8"
    env["LC_ALL"] = "C.UTF-8"
    env["LANGUAGE"] = "en"
    env["DOTNET_CLI_UI_LANGUAGE"] = "en"

    # Bytes, not text mode: universal newlines would cut a name at a carriage return.
    proc = subprocess.run(cmd, env=env, capture_output=True, check=False)
    stdout = proc.stdout.decode("utf-8")
    if proc.returncode != 0:
        raise RuntimeError(
            f"--list-tests failed for {name} (exit {proc.returncode}):\n"
            f"stdout:\n{stdout}\nstderr:\n{proc.stderr.decode('utf-8', errors='replace')}"
        )

    return parse_list_tests(name, stdout)


def parse_list_tests(name: str, stdout: str) -> list[str]:
    """The names, sorted, of the output of `--list-tests`."""
    # Only "\n" ends a line: str.splitlines also cuts at U+2028, U+0085 and others inside a name.
    lines = [line.removesuffix("\r") for line in stdout.split("\n")]
    summary_idx = None
    expected_count = None
    for idx, line in enumerate(lines):
        for pattern in SUMMARY_PATTERNS:
            match = pattern.search(line)
            if match:
                summary_idx = idx
                expected_count = int(match.group(1))
                break
        if summary_idx is not None:
            break

    if summary_idx is None or expected_count is None:
        raise RuntimeError(
            f"Could not find test discovery summary for {name}. Tail of output:\n"
            + "\n".join(lines[-20:])
        )

    tests = [line[2:] for line in lines[1:summary_idx] if line.startswith("  ")]
    if len(tests) != expected_count:
        raise RuntimeError(
            f"Discovery parse mismatch for {name}: summary reported {expected_count} "
            f"tests, but parsed {len(tests)} indented test lines."
        )

    tests.sort()
    return tests


def main() -> int:
    args = parse_args()
    solution_path = Path(args.solution).resolve()
    repo_root = solution_path.parent

    projects_data: dict[str, dict[str, object]] = {}
    total = 0

    for csproj in sorted(load_solution_projects(solution_path), key=lambda p: p.stem):
        csproj_text = csproj.read_text(encoding="utf-8")
        if not is_test_project(csproj_text):
            continue

        name = csproj.stem
        pg = reaches_postgres(csproj, csproj_text)
        tests = discover_project_tests(csproj, csproj_text, args.configuration)
        total += len(tests)
        rel_path = csproj.relative_to(repo_root).as_posix()

        projects_data[name] = {
            "path": rel_path,
            "reaches_postgres": pg,
            "count": len(tests),
            "tests": tests,
        }
        print(f"  {name:40s} count={len(tests):5d}  postgres={str(pg).lower()}")

    if not projects_data:
        print("ERROR: No test projects discovered in solution.", file=sys.stderr)
        return 1

    manifest = {
        "total": total,
        "projects": projects_data,
    }

    output_path = Path(args.output)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"Discovered {total} tests across {len(projects_data)} test projects -> {output_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
