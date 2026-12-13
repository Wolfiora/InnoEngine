"""Compare two observe.swift traces from matching viewports on a 60 Hz display."""

import csv
import json
import math
import statistics
import sys
from pathlib import Path


def distribution(samples):
    if not samples:
        raise ValueError("Missing samples")
    return {
        "n": len(samples),
        "median": statistics.median(samples),
        "p95": sorted(samples)[math.ceil(len(samples) * 0.95) - 1],
        "max": max(samples),
    }


def measure(rows, *, play):
    # A delayed screen callback can arrive after a key posted on the same clock.
    events = sorted((int(time), kind, list(map(int, values))) for kind, time, *values in rows)
    pending = None
    edit = None
    pressed = False
    switched = False
    last = None
    down = []
    up = []
    gaps = []
    transition_gaps = []
    result = {}
    for time, kind, values in events:
        if kind == "key":
            if last is None or pending is not None or edit or values != [int(not pressed)]:
                raise ValueError("Missing baseline, response or alternating key edge")
            pending = time
            continue
        if kind == "edit":
            if not play or pending is not None or edit or pressed or not up:
                raise ValueError("Unexpected edit")
            edit = time
            continue
        if kind != "frame":
            raise ValueError(f"Unknown event {kind}")
        red, green, blue = values
        # A cleared or obscured surface cannot acknowledge a key or a new revision.
        if blue < 12 or blue > 250 or 64 < red < 192 or 64 < green < 192:
            if edit and not switched:
                result["invalidSwitchFrames"] = result.get("invalidSwitchFrames", 0) + 1
                continue
            raise ValueError(f"Unexpected probe pixel at {time}: {values}")
        if last is not None and values == last[1]:
            continue
        if last is not None and (down or pending is not None):
            gap = (time - last[0]) / 1e6
            if edit is None:
                gaps.append(gap)
            elif not switched:
                transition_gaps.append(gap)
        if (red >= 192) != pressed:
            if pending is None:
                raise ValueError("Unmatched key transition")
            pressed = not pressed
            (down if pressed else up).append((time - pending) / 1e6)
            pending = None
        if (green >= 192) != switched:
            if not edit or switched:
                raise ValueError("Unexpected revision transition")
            switched = True
            result["saveToVisibleMs"] = (time - edit) / 1e6
            result["visibleHandoffGapMs"] = transition_gaps[-1]
            result["maxGapDuringEditMs"] = max(transition_gaps)
        last = time, values

    if pending is not None or pressed or play != switched:
        raise ValueError("Incomplete key or revision response")
    result["downMs"] = distribution(down)
    result["upMs"] = distribution(up)
    result["visibleGapMs"] = distribution(gaps)
    return result


def include_viewports(result, rows, *, play):
    # Use the last settled viewport per process so initial window sizing is excluded.
    viewports = {}
    endings = {}
    for phase, pid, width, height, ticks, frequency in rows:
        timestamp = int(ticks) * 1000 / int(frequency)
        if phase == "viewport":
            viewports[pid] = ((int(width), int(height)), timestamp)
        elif phase == "last":
            endings[pid] = timestamp
        else:
            raise ValueError(f"Unknown model event {phase}")
    if len(viewports) != (2 if play else 1):
        raise ValueError("Expected a fresh model trace for exactly one workflow")
    sizes = {size for size, _ in viewports.values()}
    if len(sizes) != 1:
        raise ValueError("Viewport changed during handoff")
    result["viewport"] = sizes.pop()
    if play:
        old, new = viewports
        if old in endings:
            result["modelHandoffGapMs"] = viewports[new][1] - endings[old]


def compare(player, play):
    if player["viewport"] != play["viewport"]:
        raise ValueError("Different viewport sizes")
    if player["downMs"]["n"] != play["downMs"]["n"]:
        raise ValueError("Different key sample counts")
    return {
        "player": player,
        "play": play,
        "extraDownP95Ms": play["downMs"]["p95"] - player["downMs"]["p95"],
        "extraUpP95Ms": play["upMs"]["p95"] - player["upMs"]["p95"],
        "frameBudgetMs": 1000 / 60,
    }


def load(prefix, *, play):
    with Path(prefix + ".csv").open() as trace:
        result = measure(csv.reader(trace), play=play)
    with Path(prefix + ".model.csv").open() as trace:
        include_viewports(result, csv.reader(trace), play=play)
    return result


if __name__ == "__main__":
    player = load(sys.argv[1], play=False)
    play = load(sys.argv[2], play=True)
    print(json.dumps(compare(player, play), indent=2))
