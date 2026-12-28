"""Summarize the latest isolated Lens.WindowsTest run, without exposing profile data."""

import argparse
import json
import math
from datetime import datetime
from pathlib import Path
from statistics import median


def percentile(values):
    return round(sorted(values)[math.ceil(0.95 * len(values)) - 1], 2) if values else None


def report(path, minutes=None):
    # Each --soak appends samples. Never mix an earlier build or a stopped attempt
    # into the latest run, even when reusing the same QA output directory.
    rows = []
    with path.open(encoding="utf-8-sig") as stream:
        for line in stream:
            if not line.endswith("\n"):
                continue
            row = json.loads(line)
            if rows and rows[-1]["baseline"] != row["baseline"]:
                rows.clear()
            if minutes is None or row["elapsed"] <= minutes * 60:
                rows.append(row)
    if not rows:
        raise ValueError("No complete samples")
    last = rows[-1]
    intervals = []
    previous = [None] * last["windowCount"]
    for row in rows:
        for index, timestamp in enumerate(row["latest"]):
            if timestamp is None:
                continue
            current = datetime.fromisoformat(timestamp)
            if previous[index] is not None and previous[index] != current:
                intervals.append((current - previous[index]).total_seconds())
            previous[index] = current
    idle = [row["rss"] for row in rows if not row["active"] and not row["browsers"]]
    return {
        "started": last["baseline"],
        "seconds": last["elapsed"],
        "widgets": last["windowCount"],
        "successful": sum(last["observed"]),
        "minimumPerWidget": min(last["observed"]),
        "failures": last["failed"],
        "pageLoads": last["Navigations"],
        "captures": last.get("Captures"),
        "maxSurfaces": last["PeakSurfaces"],
        "maxBrowserProcesses": last["peakBrowsers"],
        "maxRendererProcesses": last["peakRenderers"],
        "cycleMedianSeconds": round(median(intervals), 2) if intervals else None,
        "cycleP95Seconds": percentile(intervals),
        "idleMedianMiB": round(median(idle) / 2**20, 2) if idle else None,
        "processSumPeakMiB": round(max(row["sum"] for row in rows) / 2**20, 2),
        "refreshCpuP95Percent": percentile([row["cpuPercent"] for row in rows if "cpuPercent" in row and row["active"]]),
        "idleCpuP95Percent": percentile([row["cpuPercent"] for row in rows if "cpuPercent" in row and not row["active"] and not row["browsers"]]),
        "dispatcherLagP95Ms": percentile([row["dispatcherLagMs"] for row in rows if "dispatcherLagMs" in row]),
        "dispatcherLagPeakMs": max((row.get("dispatcherLagMs", 0) for row in rows), default=0) if "dispatcherLagMs" in last else None,
    }


def compare(current, baseline):
    def delta(key):
        a, b = current.get(key), baseline.get(key)
        return round(a - b, 2) if isinstance(a, (int, float)) and isinstance(b, (int, float)) else None

    return {
        "capturesDelta": delta("captures"),
        "pageLoadsDelta": delta("pageLoads"),
        "cycleP95DeltaSeconds": delta("cycleP95Seconds"),
        "idleMedianDeltaMiB": delta("idleMedianMiB"),
        "processSumPeakDeltaMiB": delta("processSumPeakMiB"),
        "refreshCpuP95DeltaPercent": delta("refreshCpuP95Percent"),
        "dispatcherLagP95DeltaMs": delta("dispatcherLagP95Ms"),
        "dispatcherLagPeakDeltaMs": delta("dispatcherLagPeakMs"),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", type=Path, nargs="+")
    parser.add_argument("--minutes", type=int, help="compare the first N minutes of each run")
    parser.add_argument("--baseline", type=Path, help="compare each report against a baseline jsonl run")
    args = parser.parse_args()
    reports = [report(path, args.minutes) for path in args.paths]
    if args.baseline:
        base = report(args.baseline, args.minutes)
        output = [{"baseline": base, "current": item, "delta": compare(item, base)} for item in reports]
        print(json.dumps(output, indent=2))
    else:
        print(json.dumps(reports, indent=2))
