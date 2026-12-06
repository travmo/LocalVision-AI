#!/usr/bin/env python3
"""Collect exact restored NuGet metadata and notice files for manual license review."""
import argparse
import hashlib
import json
import shutil
import xml.etree.ElementTree as ET
from pathlib import Path

def local_name(tag):
    return tag.rsplit("}", 1)[-1]

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", required=True, type=Path)
    parser.add_argument("--audit", required=True, type=Path)
    args = parser.parse_args()
    packages = set()
    for component in ("server", "module"):
        report = json.loads((args.audit / f"{component}-packages.json").read_text())
        for project in report["projects"]:
            for framework in project["frameworks"]:
                for category in ("topLevelPackages", "transitivePackages"):
                    for package in framework.get(category, []):
                        packages.add((package["id"].lower(), package["resolvedVersion"].lower()))
    if not packages:
        raise ValueError("No restored packages found")
    output = args.audit / "license-evidence"
    output.mkdir(parents=True, exist_ok=True)
    records = []
    for name, version in sorted(packages):
        source = args.cache / name / version
        dest = output / name / version
        dest.mkdir(parents=True, exist_ok=True)
        spec = source / (name + ".nuspec")
        record = {"package": name, "version": version, "license": None,
                  "licenseType": None, "licenseUrl": None, "notices": [], "issues": []}
        if not spec.is_file():
            record["issues"].append("Restored nuspec missing")
            records.append(record)
            continue
        shutil.copyfile(spec, dest / spec.name)
        metadata = next(n for n in ET.parse(spec).getroot() if local_name(n.tag) == "metadata")
        for element in metadata:
            tag = local_name(element.tag)
            if tag == "license":
                record["license"] = (element.text or "").strip()
                record["licenseType"] = element.get("type")
            elif tag == "licenseUrl":
                record["licenseUrl"] = (element.text or "").strip()
        candidates = set()
        for path in source.rglob("*"):
            if path.is_file() and any(word in path.name.lower() for word in ("license", "licence", "notice", "copyright", "thirdparty", "third-party")):
                if path.suffix.lower() not in (".dll", ".so", ".dylib", ".exe"):
                    candidates.add(path)
        if record["licenseType"] == "file":
            path = source / (record["license"] or "")
            if path.is_file() and path.resolve().is_relative_to(source.resolve()):
                candidates.add(path)
            else:
                record["issues"].append("Declared license file missing or outside package")
        for path in sorted(candidates):
            if not path.resolve().is_relative_to(source.resolve()):
                continue
            rel = path.relative_to(source)
            if path.stat().st_size > 5 * 1024 * 1024:
                record["issues"].append(f"Notice exceeds collection size limit: {rel}")
                continue
            target = dest / rel
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, target)
            record["notices"].append({"path": str(rel), "sha256": hashlib.sha256(target.read_bytes()).hexdigest()})
        if not record["license"] and not record["licenseUrl"] and not record["notices"]:
            record["issues"].append("No license metadata or notice found")
        records.append(record)
    (output / "index.json").write_text(json.dumps(records, indent=2) + "\n", encoding="utf-8")
    print(f"License evidence collected for {len(records)} restored package/version identities; "
          f"{sum(bool(r['issues']) for r in records)} require follow-up.")
    # Evidence collection is not legal clearance. Unresolved entries are recorded for review.

if __name__ == "__main__":
    main()
