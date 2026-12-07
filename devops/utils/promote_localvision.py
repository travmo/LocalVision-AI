"""Validate and promote a GHCR manifest without rebuilding or changing its bytes."""
import base64
import hashlib
import json
import os
import re
import urllib.error
import urllib.parse
import urllib.request

REPO = "travmo/LocalVision-AI"
IMAGE = "travmo/localvision-ai"
REGISTRY = "https://ghcr.io"
ACCEPT = ", ".join((
    "application/vnd.oci.image.manifest.v1+json",
    "application/vnd.docker.distribution.manifest.v2+json",
    "application/vnd.oci.image.index.v1+json",
    "application/vnd.docker.distribution.manifest.list.v2+json",
))


def request(url, headers, method="GET", data=None, missing=False):
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=30) as response:
            return response.read(), response.headers
    except urllib.error.HTTPError as exc:
        if missing and exc.code == 404:
            return None, None
        raise RuntimeError(f"HTTP {exc.code}: {method} {url.split('?')[0]}") from None


def valid_inputs(channel, revision, digest, version):
    if channel not in ("beta", "stable"):
        raise ValueError("Invalid channel")
    if not re.fullmatch(r"[0-9a-f]{40}", revision):
        raise ValueError("Expected full lowercase commit SHA")
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", digest):
        raise ValueError("Expected exact manifest digest")
    base = r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)"
    suffix = r"-beta\.(?:0|[1-9][0-9]*)" if channel == "beta" else ""
    if not re.fullmatch(base + suffix, version):
        raise ValueError("Version does not match release channel")


def sha(data):
    return "sha256:" + hashlib.sha256(data).hexdigest()


def validated_run(run, revision, jobs, artifacts):
    """Reject historic or incomplete candidate runs, even if overall CI was green."""
    if (run.get("head_sha") != revision or run.get("head_branch") != "develop"
            or run.get("conclusion") != "success" or run.get("event") != "push"):
        return False
    required_jobs = {"telemetry", "candidate", "security-inventory"}
    passed_jobs = {j.get("name") for j in jobs if j.get("conclusion") == "success"}
    required_artifacts = {"localvision-" + name + "-" + revision
                          for name in ("dependencies", "nuget", "security")}
    retained = {a.get("name") for a in artifacts
                if not a.get("expired", True) and a.get("size_in_bytes", 0) > 0}
    return required_jobs <= passed_jobs and required_artifacts <= retained


def main():
    channel, revision, digest, version = (os.environ[k] for k in
                                         ("CHANNEL", "REVISION", "DIGEST", "VERSION"))
    valid_inputs(channel, revision, digest, version)
    publish = os.environ.get("PUBLISH") == "true"
    if publish and os.environ.get("APPROVAL") != "PROMOTE " + channel.upper():
        raise RuntimeError("Explicit release approval phrase required")
    token = os.environ["GH_TOKEN"]
    github = {"Authorization": "Bearer " + token, "Accept": "application/vnd.github+json",
              "X-GitHub-Api-Version": "2022-11-28", "User-Agent": "LocalVision-release"}
    # The API's status filter can omit a completed run. Verify success below
    # from each exact-revision run's returned conclusion.
    params = urllib.parse.urlencode({"head_sha": revision, "branch": "develop",
                                    "event": "push", "per_page": 100})
    raw, _ = request(f"https://api.github.com/repos/{REPO}/actions/workflows/localvision-branding.yml/runs?{params}", github)
    runs = json.loads(raw)["workflow_runs"]
    verified = False
    for run in runs:
        if (run.get("head_sha") != revision or run.get("head_branch") != "develop"
                or run.get("conclusion") != "success" or run.get("event") != "push"):
            continue
        run_id = run["id"]
        jobs_raw, _ = request(f"https://api.github.com/repos/{REPO}/actions/runs/{run_id}/attempts/{run['run_attempt']}/jobs?per_page=100", github)
        artifacts_raw, _ = request(f"https://api.github.com/repos/{REPO}/actions/runs/{run_id}/artifacts?per_page=100", github)
        if validated_run(run, revision, json.loads(jobs_raw)["jobs"],
                         json.loads(artifacts_raw)["artifacts"]):
            verified = True
            print(f"Verified candidate security evidence is retained in workflow {run_id}")
            break
    if not verified:
        raise RuntimeError("No successful develop candidate with retained dependency and security evidence")
    scope = "pull,push" if publish else "pull"
    auth = base64.b64encode((os.environ["GITHUB_ACTOR"] + ":" + token).encode()).decode()
    query = urllib.parse.urlencode({"service": "ghcr.io", "scope": f"repository:{IMAGE}:{scope}"})
    raw, _ = request(REGISTRY + "/token?" + query, {"Authorization": "Basic " + auth})
    registry = {"Authorization": "Bearer " + json.loads(raw)["token"], "Accept": ACCEPT}
    endpoint = REGISTRY + "/v2/" + IMAGE + "/manifests/"

    def manifest(tag, missing=False):
        return request(endpoint + tag, registry, missing=missing)

    candidate, headers = manifest("preview-" + revision)
    if sha(candidate) != digest or headers.get("Docker-Content-Digest") != digest:
        raise RuntimeError("Candidate digest does not match approved digest")
    by_digest, _ = manifest(digest)
    if by_digest != candidate:
        raise RuntimeError("Digest-addressed manifest differs")
    if channel == "stable":
        beta, _ = manifest("beta")
        if sha(beta) != digest:
            raise RuntimeError("Stable must promote the current beta digest")
    existing, _ = manifest(version, missing=True)
    if existing is not None and sha(existing) != digest:
        raise RuntimeError("Version tag already points to different bytes")
    print(f"Validated {revision} {digest} for {channel} / {version}")
    if not publish:
        print("Read-only validation; no tags changed.")
        return
    content_type = headers.get("Content-Type", "").split(";")[0]
    if content_type not in ACCEPT.split(", "):
        raise RuntimeError("Unsupported manifest content type")
    # Preserve exact bytes, including image config and OCI metadata.
    # Version first; if the moving tag fails, retry the same inputs.
    for tag in (version, channel):
        request(endpoint + tag, {**registry, "Content-Type": content_type},
                method="PUT", data=candidate)
        verified, _ = manifest(tag)
        if sha(verified) != digest:
            raise RuntimeError(f"Post-publication digest mismatch: {tag}")
        print(f"Published {tag} at {digest}")


if __name__ == "__main__":
    main()
