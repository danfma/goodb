#!/usr/bin/env python3
"""The slowest classes of the results of a run: classes.py <file.trx>... Writes markdown; `--names <n>` writes only names."""

from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from datetime import datetime
from pathlib import Path

NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def main() -> None:
    names = 0
    files = sys.argv[1:]
    if files[0] == "--names":
        names = int(files[1])
        files = files[2:]

    for file in files:
        root = ET.parse(file).getroot()
        class_of = {
            test.get("id"): test.find(f"{NS}TestMethod").get("className", "").split(",")[0].split(".")[-1]
            for test in root.iter(f"{NS}UnitTest")
        }
        seconds: dict[str, list[float]] = defaultdict(list)
        begins, ends = [], []
        longest: dict[str, tuple[float, str]] = defaultdict(lambda: (0.0, ""))
        for item in root.iter(f"{NS}UnitTestResult"):
            hours, minutes, rest = item.get("duration", "0:0:0").split(":")
            spent = int(hours) * 3600 + int(minutes) * 60 + float(rest)
            owner = class_of.get(item.get("testId"), "?")
            seconds[owner].append(spent)
            longest[owner] = max(longest[owner], (spent, item.get("testName", "")))
            begins.append(datetime.fromisoformat(item.get("startTime")))
            ends.append(datetime.fromisoformat(item.get("endTime")))

        slowest = sorted(seconds.items(), key=lambda pair: -sum(pair[1]))
        if names:
            print("\n".join(owner for owner, _ in slowest[:names]))
            continue

        total = sum(map(sum, seconds.values()))
        wall = (max(ends) - min(begins)).total_seconds()
        print(f"\n### {Path(file).stem}: {sum(map(len, seconds.values()))} tests in {wall:.0f} s, {total:.0f} s of tests\n")
        print("| Class | Tests | Seconds of its tests | Of all | Its longest test, s |\n| --- | ---: | ---: | ---: | --- |")
        for owner, spent in slowest[:10]:
            most, name = longest[owner]
            print(f"| {owner} | {len(spent)} | {sum(spent):.0f} | {100 * sum(spent) / total:.0f}% | {most:.1f} `{name[:80]}` |")


if __name__ == "__main__":
    main()
