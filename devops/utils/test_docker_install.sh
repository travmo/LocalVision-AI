#!/usr/bin/env bash
# Isolated runner-only integration test. Never invoke against production paths.
set -euo pipefail
candidate=${1:?candidate image required}
baseline=${2:-}
image=${baseline:-$candidate}
if [ -n "$baseline" ]; then
    test "$(docker image inspect -f '{{.Id}}' "$baseline")" != "$(docker image inspect -f '{{.Id}}' "$candidate")"
fi
root=$(mktemp -d)
name="lv-install-test-$$"
base=http://127.0.0.1:32175
cleanup() {
    docker logs --tail 100 "$name" 2>/dev/null || true
    docker rm -f "$name" >/dev/null 2>&1 || true
    sudo rm -rf -- "$root"
}
trap cleanup EXIT
mkdir -p "$root"/{data,modules,custom-models}
start() {
    docker run -d --name "$name" --cpus=2 --memory=4g \
        --tmpfs /tmp:rw,nosuid,nodev,size=2g,mode=1777 \
        -e ASPNETCORE_TEMP=/tmp -p 127.0.0.1:32175:32168 \
        -v "$root/data:/etc/codeproject/ai" \
        -v "$root/modules:/app/modules" \
        -v "$root/custom-models:/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models:ro" \
        "$image"
    for i in $(seq 1 60); do
        if curl -fsS --max-time 5 "$base/v1/server/telemetry" > "$root/summary.json"; then
            return
        fi
        sleep 2
    done
    return 1
}
sample() {
    for i in $(seq 1 60); do
        if curl -fsS --max-time 5 "$base/v1/server/telemetry/resources?minutes=60" > "$root/resources.json" &&
            python3 -c 'import json,sys; p=json.load(open(sys.argv[1]))["points"]; assert p and p[-1]["workingSetBytes"]>0 and p[-1]["cgroupCpuQuotaCores"]==2 and p[-1]["cgroupMemoryLimitBytes"]==4294967296' "$root/resources.json"; then
            return
        fi
        sleep 2
    done
    return 1
}
check_mounts() {
    test "$(docker inspect -f '{{.Image}}' "$name")" = "$(docker image inspect -f '{{.Id}}' "$image")"
    docker inspect "$name" > "$root/inspect.json"
    python3 - "$root/inspect.json" <<'PY'
import json,sys
c=json.load(open(sys.argv[1]))[0]
mounts={m["Destination"]:m for m in c["Mounts"]}
for path in ("/etc/codeproject/ai", "/app/modules"):
    assert mounts[path]["Type"]=="bind" and mounts[path]["RW"]
assert not mounts["/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models"]["RW"]
assert not c["HostConfig"]["Privileged"]
assert c["State"]["Running"] and not c["State"]["OOMKilled"] and c["RestartCount"]==0
PY
}
start
check_mounts
curl -fsS --max-time 10 "$base/" | grep -F 'LocalVision AI | Inference Server' > /dev/null
curl -fsS --max-time 10 "$base/explorer.html" | grep -F 'LocalVision AI | Explorer' > /dev/null
sample
docker stop --timeout 75 "$name"
test "$(docker inspect -f '{{.State.ExitCode}}' "$name")" = 0
test "$(docker inspect -f '{{.State.OOMKilled}}' "$name")" = false
# Preserve exact original archive filenames and hashes to prove replacement does not overwrite them.
sudo python3 - "$root" <<'PY'
import hashlib,json,sys
from pathlib import Path
root=Path(sys.argv[1])
archive=root/"data"/"telemetry-archive-v1"
files=list(archive.glob("*.json"))
assert files
assert any(json.loads(p.read_text())["resources"] for p in files)
(root/"original-hashes.json").write_text(json.dumps({p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in files}))
PY
docker rm "$name"
if [ -n "$baseline" ]; then
    sudo tar -C "$root" -cf "$root/pre-upgrade.tar" data modules
    image="$candidate"
fi
start
check_mounts
sample
docker stop --timeout 75 "$name"
test "$(docker inspect -f '{{.State.ExitCode}}' "$name")" = 0
test "$(docker inspect -f '{{.State.OOMKilled}}' "$name")" = false
sudo python3 - "$root" <<'PY'
import hashlib,json,sys
from pathlib import Path
root=Path(sys.argv[1])
archive=root/"data"/"telemetry-archive-v1"
original=json.loads((root/"original-hashes.json").read_text())
files=list(archive.glob("*.json"))
for name,digest in original.items():
    assert hashlib.sha256((archive/name).read_bytes()).hexdigest()==digest
sessions={json.loads(p.read_text())["sessionId"] for p in files}
assert len(sessions)>=2, "Expected separate sessions after recreation"
print("Fresh installation and same-image replacement preserved telemetry across",len(sessions),"sessions.")
PY

if [ -n "$baseline" ]; then
    # Test the documented restore-based rollback. Preserve upgraded storage separately.
    docker rm "$name"
    sudo mv "$root/data" "$root/upgraded-data"
    sudo mv "$root/modules" "$root/upgraded-modules"
    sudo tar -C "$root" -xf "$root/pre-upgrade.tar"
    image="$baseline"
    start
    check_mounts
    sample
    docker stop --timeout 75 "$name"
test "$(docker inspect -f '{{.State.ExitCode}}' "$name")" = 0
test "$(docker inspect -f '{{.State.OOMKilled}}' "$name")" = false
    sudo python3 - "$root" <<'PY'
import hashlib,json,sys
from pathlib import Path
root=Path(sys.argv[1])
original=json.loads((root/"original-hashes.json").read_text())
for folder in ("data", "upgraded-data"):
    archive=root/folder/"telemetry-archive-v1"
    for name,digest in original.items():
        assert hashlib.sha256((archive/name).read_bytes()).hexdigest()==digest
    assert len({json.loads(p.read_text())["sessionId"] for p in archive.glob("*.json")})>=2
print("Cross-version upgrade and restore-based rollback preserved original archive bytes.")
PY
fi
