#!/usr/bin/env python3
"""Compare two local benchmark_detection.py reports; never contacts either server."""
import argparse
import json
import math
import pathlib
import sys


def phases(report):
    result = {}
    for phase in report["phases"]:
        for model, stats in phase["models"].items():
            key = (phase["workers"], model)
            if key in result:
                raise ValueError("Duplicate benchmark phase/model")
            result[key] = stats
    return result


def compare(baseline, candidate, mean_limit=5.0, p95_limit=10.0, minimum=30):
    for field in ("models", "requests_per_model", "warmup_per_model", "confidence", "image_sha256", "timeout_seconds"):
        if baseline[field] != candidate[field]:
            raise ValueError("Benchmark configuration differs: " + field)
    if baseline["requests_per_model"] < minimum:
        raise ValueError("Too few requests per model and phase")
    for report in (baseline, candidate):
        models = report["models"]
        hashes = report["image_sha256"]
        if (not models or len(set(models)) != len(models) or set(hashes) != set(models)
            or any(not isinstance(h, str) or len(h) != 64 or any(ch not in "0123456789abcdef" for ch in h)
                   for h in hashes.values())):
            raise ValueError("Missing or invalid benchmark image identity")
        workers = [phase["workers"] for phase in report["phases"]]
        if (not workers or len(set(workers)) != len(workers)
            or any(type(n) is not int or not 1 <= n <= 8 for n in workers)
            or any(set(phase["models"]) != set(models) for phase in report["phases"])):
            raise ValueError("Incomplete or invalid benchmark phase coverage")
        if report["warmup_per_model"] < 1:
            raise ValueError("At least one warmup request per model is required")
    left, right = phases(baseline), phases(candidate)
    if not left or left.keys() != right.keys():
        raise ValueError("Benchmark phase/model coverage differs or is empty")
    rows = []
    for key, old in sorted(left.items()):
        new = right[key]
        issues, changes = [], {}
        for label, stats in (("baseline", old), ("candidate", new)):
            if stats["errors"] or stats["successes"] != baseline["requests_per_model"]:
                issues.append(label + " has unsuccessful requests")
            if stats["label_counts_match_warmup"] != stats["successes"]:
                issues.append(label + " label counts vary from its warmup")
        if old["label_patterns"] != new["label_patterns"]:
            issues.append("label patterns differ between reports")
        for metric, limit in (("mean", mean_limit), ("p95", p95_limit)):
            a = (old.get("roundtrip_ms") or {}).get(metric)
            b = (new.get("roundtrip_ms") or {}).get(metric)
            if not all(isinstance(v, (int, float)) and math.isfinite(v) and v > 0 for v in (a, b)):
                issues.append("missing or invalid " + metric + " latency")
                continue
            change = (b / a - 1) * 100
            changes[metric] = {"baseline_ms": a, "candidate_ms": b,
                               "change_percent": round(change, 2), "limit_percent": limit}
            if change > limit:
                issues.append(metric + " round-trip latency exceeds regression limit")
        rows.append({"workers": key[0], "model": key[1], "latency": changes,
                     "issues": issues, "pass": not issues})
    return {"pass": all(row["pass"] for row in rows), "comparisons": rows,
            "limitations": "Input image SHA-256 identities are matched; hardware, model files, resource limits and test conditions must still be verified independently. Label-count equality is not a ground-truth accuracy or bounding-box comparison."}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=pathlib.Path)
    parser.add_argument("candidate", type=pathlib.Path)
    parser.add_argument("--mean-limit", type=float, default=5.0)
    parser.add_argument("--p95-limit", type=float, default=10.0)
    parser.add_argument("--minimum", type=int, default=30)
    args = parser.parse_args()
    if args.minimum < 1 or not all(math.isfinite(v) and v >= 0 for v in (args.mean_limit, args.p95_limit)):
        parser.error("Invalid comparison thresholds")
    try:
        result = compare(json.loads(args.baseline.read_text()), json.loads(args.candidate.read_text()),
                         args.mean_limit, args.p95_limit, args.minimum)
    except (OSError, ValueError, TypeError, KeyError) as exc:
        print("Cannot compare reports: " + str(exc), file=sys.stderr)
        return 2
    print(json.dumps(result, indent=2))
    return 0 if result["pass"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
