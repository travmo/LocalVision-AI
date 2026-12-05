"""Cross-check the Linux CPU build's NuGet inventory with shipped deps manifests."""
import csv
import json
import os
import sys
from pathlib import Path


def packages(report):
    for project in report["projects"]:
        for framework in project.get("frameworks", []):
            for category in ("topLevelPackages", "transitivePackages"):
                yield from framework.get(category, [])


def identity(package):
    return package["id"].casefold(), package["resolvedVersion"]


def load_report(path):
    report = json.loads(path.read_text())
    if report.get("version") != 1 or not report.get("projects"):
        raise ValueError(f"Unexpected or empty NuGet report: {path.name}")
    problems = report.get("problems") or []
    if any(str(p.get("level", "")).lower() in ("warning", "error") for p in problems):
        raise ValueError(f"NuGet reported incomplete or problematic audit data in {path.name}: {problems}")
    return report


def main():
    image, audit, output = map(Path, sys.argv[1:])
    with (image / "nuget-runtime.tsv").open() as f:
        rows = list(csv.DictReader(f, delimiter="\t"))
    lines = ["# Independent NuGet audit", "",
             "Compared Linux CPU build package-list results with image runtime manifest records.",
             "Build-only packages can appear in the resolved graph.", ""]
    incomplete = False
    for component in ("server", "module"):
        shipped = {(r["package"].casefold(), r["version"])
                   for r in rows if r["component"] == component}
        resolved = {identity(p) for p in packages(load_report(audit / f"{component}-packages.json"))}
        advisory_report = load_report(audit / f"{component}-advisories.json")
        missing = shipped - resolved
        if not shipped or not resolved or missing:
            incomplete = True
        findings = set()
        for p in packages(advisory_report):
            key = identity(p)
            for v in p.get("vulnerabilities", []):
                findings.add((p["id"], key[1], v.get("severity", "unknown"),
                              v.get("advisoryurl", v.get("advisoryUrl", "unreported")),
                              "runtime manifest" if key in shipped else "other resolved package"))
        lines += [f"## {component}", "",
                  f"- Runtime package/version records: {len(shipped)}",
                  f"- Resolved package/version records: {len(resolved)}",
                  f"- Runtime records missing from resolved graph: {len(missing)}",
                  f"- Independent advisory records: {len(findings)}", ""]
        for name, version in sorted(missing):
            lines.append(f"- Coverage gap: {name} {version}")
        if findings:
            lines += ["", "| Package | Version | Severity | Advisory | Scope |",
                      "|---|---|---|---|---|"]
            for finding in sorted(findings):
                lines.append("| " + " | ".join(str(v).replace("|", "/").replace("\n", " ") for v in finding) + " |")
        lines.append("")
    lines += ["This does not establish native-code, runtime, or OS vulnerability coverage.",
              "Findings are report-only; incomplete package identity coverage fails this check."]
    summary = "\n".join(lines) + "\n"
    output.write_text(summary)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as f:
            f.write(summary)
    print(summary)
    if incomplete:
        raise SystemExit("NuGet runtime identity coverage is incomplete")


if __name__ == "__main__":
    main()
