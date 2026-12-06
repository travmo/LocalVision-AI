#!/usr/bin/env bash
# Capture what the exact runtime candidate contains, without running its server.
set -euo pipefail
image=${1:?image required}
out=${2:?output directory required}
mkdir -p "$out"
container=$(docker create "$image")
trap 'docker rm -v "$container" >/dev/null' EXIT
docker image inspect --format '{{.Id}}' "$image" > "$out/image-id.txt"
docker image inspect --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' "$image" > "$out/revision.txt"
docker cp "$container:/app/server/CodeProject.AI.Server.deps.json" "$out/server.deps.json"
docker cp "$container:/app/licenses/nuget/runtime-license-packages.tsv" "$out/runtime-license-packages.tsv"
docker cp "$container:/app/preinstalled-modules/ObjectDetectionYOLOv5Net/bin/ObjectDetectionYOLOv5Net.deps.json" "$out/module.deps.json"
docker run --rm --network none --entrypoint /bin/sh "$image" -c 'dpkg-query -W -f="\${binary:Package}\t\${Version}\n"' | LC_ALL=C sort > "$out/os-packages.tsv"
# Record source-package identity and resolve shared copyright files inside the image.
# This is evidence for corresponding-source review, not a source-code offer.
docker run --rm --network none --entrypoint /bin/sh "$image" -c '
    set -eu
    cat /etc/os-release
' > "$out/os-release.txt"
docker run --rm --network none --entrypoint /bin/sh "$image" -c '
    set -eu
    dpkg-query -W -f="\${binary:Package}\t\${Version}\t\${source:Package}\t\${source:Version}\t\${Architecture}\n" > /tmp/lv-os-source.tsv
    tab=$(printf "\t")
    while IFS="$tab" read -r package version source source_version architecture; do
        doc="/usr/share/doc/${package%%:*}/copyright"
        if [ -f "$doc" ]; then
            resolved=$(readlink -f "$doc")
        else
            resolved=MISSING
        fi
        printf "%s\t%s\t%s\t%s\t%s\t%s\n" "$package" "$version" "$source" "$source_version" "$architecture" "$resolved"
    done < /tmp/lv-os-source.tsv
' | LC_ALL=C sort > "$out/os-source-packages.tsv"
docker run --rm --network none --entrypoint dotnet "$image" --list-runtimes > "$out/dotnet-runtimes.txt"
docker run --rm --network none --entrypoint /bin/sh "$image" -c 'find /app -type f \( -name "*.so" -o -name "*.so.*" -o -name "*.dll" -o -name "*.onnx" -o -name "*.pt" -o -iname "*license*" -o -iname "*notice*" \) -print' | LC_ALL=C sort > "$out/runtime-files.txt"
docker run --rm --network none --entrypoint /bin/sh "$image" -c 'find /usr/share/doc /usr/share/dotnet /app -type f \( -iname "*license*" -o -iname "*notice*" -o -name copyright \) -print' | LC_ALL=C sort > "$out/notice-paths.txt"
# Preserve actual installed copyright/license files, not just their path names.
docker run --rm --network none --entrypoint /bin/sh "$image" -c '
    find /usr/share/doc /usr/share/dotnet /app /usr/share/common-licenses -type f \( -iname "*license*" -o -iname "*licence*" -o -iname "*notice*" -o -name copyright -o -path "/usr/share/common-licenses/*" \) -print0 |
        tar --null -T - -czf -
' > "$out/installed-license-evidence.tar.gz"
python3 - "$out" <<'PY'
import json, sys
from pathlib import Path
out=Path(sys.argv[1])
rows=set()
for component in ("server", "module"):
    deps=json.loads((out/f"{component}.deps.json").read_text())
    for identity, entry in deps["libraries"].items():
        if entry.get("type")=="package":
            name, version=identity.rsplit("/",1)
            rows.add((component,name,version))
assert rows, "No runtime dependency records"
reviewed = {tuple(line.split("\t")) for line in (out/"runtime-license-packages.tsv").read_text().splitlines() if line}
actual = {(name.lower(), version.lower()) for _,name,version in rows}
assert actual == reviewed, f"Runtime license manifest drift: missing={sorted(actual-reviewed)}, obsolete={sorted(reviewed-actual)}"
print("Runtime license manifest matches", len(actual), "package/version identities")
assert any(name=="Microsoft.ML.OnnxRuntime" for _,name,_ in rows)
(out/"nuget-runtime.tsv").write_text("component\tpackage\tversion\n"+"".join("\t".join(r)+"\n" for r in sorted(rows)))
assert (out/"os-packages.tsv").stat().st_size
import tarfile
os_packages = {tuple(line.split("\t")) for line in (out/"os-packages.tsv").read_text().splitlines() if line}
source_rows = [line.split("\t") for line in (out/"os-source-packages.tsv").read_text().splitlines() if line]
assert all(len(row) == 6 and all(row) for row in source_rows), "Incomplete OS source identity"
assert len(source_rows) == len(os_packages) and {tuple(row[:2]) for row in source_rows} == os_packages, "OS source inventory does not match installed packages"
with tarfile.open(out/"installed-license-evidence.tar.gz", "r:gz") as archive:
    evidence = {member.name.lstrip("/") for member in archive if member.isfile()}
missing = [row[0] for row in source_rows if row[5] == "MISSING" or row[5].lstrip("/") not in evidence]
print("OS source identities:", len({(row[2], row[3]) for row in source_rows}), "; binary packages:", len(source_rows))
print("OS copyright evidence unresolved:", ", ".join(missing) if missing else "none")
assert len(missing) < len(source_rows), "No OS copyright evidence resolved; investigate collection rather than treating an empty match as valid"
(out/"os-copyright-unresolved.txt").write_text("".join(name + "\n" for name in missing))
assert (out/"os-release.txt").stat().st_size

assert (out/"dotnet-runtimes.txt").stat().st_size
models=[p for p in (out/"runtime-files.txt").read_text().splitlines() if p.lower().endswith((".onnx",".pt"))]
if models:
    raise SystemExit("Unexpected model files in candidate: "+", ".join(models))
print("Runtime package records:",len(rows),"; no ONNX/PT files found under /app")
PY
