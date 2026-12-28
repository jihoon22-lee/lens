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
        "blobsWritten": last.get("blobsWritten"),
        "blobsReused": last.get("blobsReused"),
        "dbPeakKiB": round(max(row.get("dbBytes", 0) for row in rows) / 1024, 2) if "dbBytes" in last else None,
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
        "blobsWrittenDelta": delta("blobsWritten"),
        "dbPeakDeltaKiB": delta("dbPeakKiB"),
        "cycleP95DeltaSeconds": delta("cycleP95Seconds"),
        "idleMedianDeltaMiB": delta("idleMedianMiB"),
        "processSumPeakDeltaMiB": delta("processSumPeakMiB"),
        "refreshCpuP95DeltaPercent": delta("refreshCpuP95Percent"),
        "dispatcherLagP95DeltaMs": delta("dispatcherLagP95Ms"),
        "dispatcherLagPeakDeltaMs": delta("dispatcherLagPeakMs"),
    }


def check_budget(item, max_lag_p95_ms=250.0, max_browsers=1, max_surfaces=2):
    violations = []
    if item["failures"] > 0:
        violations.append(f"failures={item['failures']} > 0")
    if item["maxBrowserProcesses"] > max_browsers:
        violations.append(f"maxBrowserProcesses={item['maxBrowserProcesses']} > {max_browsers}")
    if item["maxSurfaces"] > max_surfaces:
        violations.append(f"maxSurfaces={item['maxSurfaces']} > {max_surfaces}")
    lag = item.get("dispatcherLagP95Ms")
    if isinstance(lag, (int, float)) and lag > max_lag_p95_ms:
        violations.append(f"dispatcherLagP95Ms={lag} > {max_lag_p95_ms}")
    return {"passed": not violations, "violations": violations}


if __name__ == "__main__":
    import sys

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", type=Path, nargs="+")
    parser.add_argument("--minutes", type=int, help="compare the first N minutes of each run")
    parser.add_argument("--baseline", type=Path, help="compare each report against a baseline jsonl run")
    parser.add_argument("--budget", action="store_true", help="enforce soak quality and latency budgets")
    parser.add_argument("--max-lag-p95", type=float, default=250.0, help="maximum allowed UI dispatcher p95 lag in ms")
    parser.add_argument("--max-browsers", type=int, default=1, help="maximum allowed WebView2 browser processes")
    parser.add_argument("--max-surfaces", type=int, default=2, help="maximum allowed concurrent render surfaces")
    args = parser.parse_args()
    reports = [report(path, args.minutes) for path in args.paths]
    failed_budget = False
    if args.budget:
        for item in reports:
            verdict = check_budget(item, args.max_lag_p95, args.max_browsers, args.max_surfaces)
            item["budget"] = verdict
            if not verdict["passed"]:
                failed_budget = True
    if args.baseline:
        base = report(args.baseline, args.minutes)
        output = [{"baseline": base, "current": item, "delta": compare(item, base)} for item in reports]
        print(json.dumps(output, indent=2))
    else:
        print(json.dumps(reports, indent=2))
    if failed_budget:
        sys.exit(1)
