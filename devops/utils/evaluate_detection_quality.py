#!/usr/bin/env python3
"""Evaluate locally labelled images against one or more custom detection models."""
import argparse
import collections
import hashlib
import ipaddress
import json
import math
import pathlib
import re
import urllib.parse
import urllib.request

from benchmark_detection import request


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def local_endpoint(url):
    parts = urllib.parse.urlsplit(url)
    if (parts.scheme != "http" or parts.username or parts.password or
        parts.path not in ("", "/") or parts.query or parts.fragment or not parts.port):
        raise ValueError("Use an explicit http://private-IP:port test server address")
    ip = ipaddress.ip_address(parts.hostname or "")
    allowed = ip.is_loopback or any(ip in ipaddress.ip_network(network) for network in
        ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"))
    if not allowed:
        raise ValueError("Only loopback and private LAN IP addresses are accepted")
    return url.rstrip("/")


def label_key(value):
    if not isinstance(value, str) or not value.strip():
        raise ValueError("Empty or invalid label")
    return value.strip().casefold()


def load_cases(manifest):
    raw = json.loads(manifest.read_text(encoding="utf-8"))
    if not isinstance(raw, list) or not 1 <= len(raw) <= 200:
        raise ValueError("Manifest must contain 1–200 test cases")
    cases, seen = [], set()
    root = manifest.resolve().parent
    for row in raw:
        identifier = row["id"]
        if not isinstance(identifier, str) or not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", identifier) or identifier in seen:
            raise ValueError("Case IDs must be unique short nonprivate identifiers")
        seen.add(identifier)
        path = (root / row["image"]).resolve()
        if not path.is_relative_to(root) or not path.is_file():
            raise ValueError(f"{identifier}: image must be a file inside the manifest directory")
        if not 0 < path.stat().st_size <= 10 * 1024 * 1024:
            raise ValueError(f"{identifier}: image must be 1 byte–10 MiB")
        bounds = {}
        for label, constraint in row["labels"].items():
            key = label_key(label)
            if key in bounds or not isinstance(constraint, dict) or set(constraint) - {"min", "max"}:
                raise ValueError(f"{identifier}: invalid or duplicate label constraint")
            low, high = constraint.get("min", 0), constraint.get("max")
            if (type(low) is not int or low < 0 or
                (high is not None and (type(high) is not int or high < low)) or
                (low == 0 and high is None)):
                raise ValueError(f"{identifier}: invalid or unconstrained label count")
            bounds[key] = (low, high)
        if not bounds:
            raise ValueError(f"{identifier}: at least one meaningful label constraint is required")
        cases.append((identifier, path, bounds))
    return cases


def assess(predictions, bounds):
    counts = collections.Counter()
    maximum = {}
    for p in predictions:
        label = label_key(p.get("label"))
        confidence = p.get("confidence")
        box = [p.get(key) for key in ("x_min", "y_min", "x_max", "y_max")]
        if (type(confidence) not in (int, float) or not math.isfinite(confidence) or not 0 <= confidence <= 1 or
            any(type(v) not in (int, float) or not math.isfinite(v) for v in box) or
            box[2] <= box[0] or box[3] <= box[1]):
            raise ValueError("Invalid confidence or bounding box")
        counts[label] += 1
        maximum[label] = max(maximum.get(label, 0), confidence)
    issues = []
    for label, (low, high) in sorted(bounds.items()):
        n = counts[label]
        if n < low:
            issues.append({"label": label, "kind": "below_expected_count", "actual": n, "minimum": low})
        if high is not None and n > high:
            issues.append({"label": label, "kind": "above_expected_count", "actual": n, "maximum": high})
    return {"pass": not issues, "issues": issues,
            "counts": dict(sorted(counts.items())), "maximum_confidence": dict(sorted(maximum.items()))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=pathlib.Path, required=True)
    parser.add_argument("--model", action="append", required=True)
    parser.add_argument("--url", default="http://127.0.0.1:32173")
    parser.add_argument("--confidence", type=float, default=0.7)
    parser.add_argument("--timeout", type=float, default=30)
    parser.add_argument("--output", type=pathlib.Path)
    args = parser.parse_args()
    try:
        base = local_endpoint(args.url)
        if (not 1 <= len(args.model) <= 12 or len(set(args.model)) != len(args.model) or
            not all(re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", m) for m in args.model) or
            not 0 <= args.confidence <= 1 or not 0 < args.timeout <= 120):
            raise ValueError("Invalid models, confidence or timeout")
        cases = load_cases(args.manifest)
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as exc:
        parser.error(str(exc))
    # Bypass environment proxies and refuse redirects, so image uploads stay on the
    # explicitly selected private endpoint. Run against an isolated test server only.
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    report = {"schema": 1, "confidence_requested": args.confidence, "models": args.model, "cases": []}
    for identifier, path, bounds in cases:
        image = path.read_bytes()
        if not 0 < len(image) <= 10 * 1024 * 1024:
            raise ValueError("Image size changed after manifest validation")
        case = {"id": identifier, "sha256": hashlib.sha256(image).hexdigest(), "models": {}}
        for model in args.model:
            row = request(base, model, image, args.confidence, args.timeout, opener=opener)
            if "error" in row:
                result = {"pass": False, "error": "Inference request failed"}
            else:
                try:
                    result = assess(row["predictions"], bounds)
                except (ValueError, TypeError, AttributeError):
                    result = {"pass": False, "error": "Invalid prediction response"}
            result["roundtrip_ms"] = round(row["ms"], 2)
            case["models"][model] = result
        report["cases"].append(case)
    report["summary"] = {m: {"passed": sum(c["models"][m]["pass"] for c in report["cases"]),
                              "total": len(cases)} for m in args.model}
    rendered = json.dumps(report, indent=2)
    if args.output:
        with args.output.open("x", encoding="utf-8") as out:
            out.write(rendered + "\n")
    print(rendered)
    return 0 if all(s["passed"] == s["total"] for s in report["summary"].values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
