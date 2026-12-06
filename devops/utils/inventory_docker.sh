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
docker run --rm --network none --entrypoint dotnet "$image" --list-runtimes > "$out/dotnet-runtimes.txt"
docker run --rm --network none --entrypoint /bin/sh "$image" -c 'find /app -type f \( -name "*.so" -o -name "*.so.*" -o -name "*.dll" -o -name "*.onnx" -o -name "*.pt" -o -iname "*license*" -o -iname "*notice*" \) -print' | LC_ALL=C sort > "$out/runtime-files.txt"
docker run --rm --network none --entrypoint /bin/sh "$image" -c 'find /usr/share/doc /usr/share/dotnet /app -type f \( -iname "*license*" -o -iname "*notice*" -o -name copyright \) -print' | LC_ALL=C sort > "$out/notice-paths.txt"
# Preserve actual installed copyright/license files, not just their path names.
docker run --rm --network none --entrypoint /bin/sh "$image" -c '
    find /usr/share/doc /usr/share/dotnet /app -type f \\( -iname "*license*" -o -iname "*licence*" -o -iname "*notice*" -o -name copyright \\) -print0 |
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
assert (out/"dotnet-runtimes.txt").stat().st_size
models=[p for p in (out/"runtime-files.txt").read_text().splitlines() if p.lower().endswith((".onnx",".pt"))]
if models:
    raise SystemExit("Unexpected model files in candidate: "+", ".join(models))
print("Runtime package records:",len(rows),"; no ONNX/PT files found under /app")
PY
