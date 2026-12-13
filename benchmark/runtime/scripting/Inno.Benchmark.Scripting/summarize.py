"""Summarize complete observe.py JSONL runs, grouped by package mode."""

import json
import math
import sys
from collections import Counter, defaultdict


def read_runs(paths):
    groups = defaultdict(list)
    for path in paths:
        current = None
        with open(path, encoding="utf-8") as stream:
            for line in stream:
                row = json.loads(line)
                if "pid" in row:
                    if current is not None:
                        raise ValueError(f"Incomplete run in {path}")
                    current = row
                    counts = Counter()
                    continue
                phase = row["phase"]
                counts[phase] += 1
                groups[current["packages"]].append(row)
                if phase == "shutdown":
                    if counts["cold"] != 1 or any(
                        counts[key] != current["samples"] for key in ("unchanged", "edit", "play")
                    ):
                        raise ValueError(f"Incomplete run in {path}: {counts}")
                    current = None
        if current is not None:
            raise ValueError(f"Missing shutdown in {path}")
    return groups


def distribution(name, values, limit=None):
    values = sorted(values)
    count = len(values)
    median = values[math.ceil(count * 0.50) - 1]
    high = values[math.ceil(count * 0.95) - 1]
    print(f"  {name} n={count} p50={median:.2f} p95={high:.2f} max={values[-1]:.2f}", end="")
    if limit is not None:
        print(f" over {limit} ms={sum(value > limit for value in values)}", end="")
    print()


def peaks(phase, rows):
    launches = Counter(role for row in rows for role in row["launches"].values())
    metrics = ("rssMiB", "processes", "threads", "gapMs")
    maxima = {key: round(max(row[key] for row in rows), 2) for key in metrics}
    print(f"{phase} peaks {maxima} observed launches {dict(launches)}")


def summarize(rows):
    peaks("all", rows)
    for phase in ("cold", "unchanged", "edit", "enter", "play"):
        samples = [row for row in rows if row["phase"] == phase]
        if not samples:
            continue
        peaks(phase, samples)
        limits = {"dispatchMs": 16.7, "boundaryMs": 16.7, "publishedMs": 500}
        if phase == "unchanged":
            limits["resultMs"] = 100
        for key, value in samples[0].items():
            if key.endswith("Ms") and value is not None:
                distribution(key, (row[key] for row in samples), limits.get(key))
        if phase == "edit":
            print("  publication bounded by result", sum(not row["observed"] for row in samples))
        if phase == "play":
            distribution("frameMs", (ms for row in samples for ms in row["frames"]), 16.7)
            distribution("worstFrameMs", (max(row["frames"]) for row in samples), 16.7)
        stages = defaultdict(list)
        for row in samples:
            totals = Counter()
            for name, elapsed in row.get("stages", {}).items():
                totals[name.partition(" source ")[0]] += elapsed
            for name, elapsed in totals.items():
                stages[name].append(elapsed)
        for name, values in stages.items():
            distribution(name, values)


if __name__ == "__main__":
    for packages, records in read_runs(sys.argv[1:]).items():
        print("packages" if packages else "plain")
        summarize(records)
