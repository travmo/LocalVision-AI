#!/usr/bin/env python3
"""Check API routing and the actual worker without external models or camera images."""
import argparse
import json
import time
import urllib.error
import urllib.request
import uuid


# A 1x1 PNG. Model-name checks run before any decoding, so no camera image is involved.
TINY_PNG = bytes.fromhex(
    "89504e470d0a1a0a0000000d4948445200000001000000010802000000"
    "907753de0000000c49444154785e636060600000000400010fd2ade40000000049454e44ae426082"
)


def post(base, route, fields=None, image=None):
    data = b""
    headers = {}
    if fields or image is not None:
        boundary = uuid.uuid4().hex
        data = b"".join(
            (f"--{boundary}\r\nContent-Disposition: form-data; name=\"{key}\"\r\n\r\n{value}\r\n").encode()
            for key, value in (fields or {}).items()
        )
        if image is not None:
            data += (f"--{boundary}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"test.png\"\r\n"
                     "Content-Type: image/png\r\n\r\n").encode() + image + b"\r\n"
        data += f"--{boundary}--\r\n".encode()
        headers["Content-Type"] = "multipart/form-data; boundary=" + boundary
    request = urllib.request.Request(base.rstrip("/") + route, data=data, headers=headers, method="POST")
    with urllib.request.urlopen(request, timeout=10) as response:
        if response.status != 200 or response.headers.get_content_type() != "application/json":
            raise AssertionError(f"{route}: unexpected HTTP response")
        result = json.load(response)
    if not isinstance(result, dict):
        raise AssertionError(f"{route}: expected JSON object")
    return result


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def worker_metadata(result, command):
    require(result.get("moduleId") == "ObjectDetectionYOLOv5Net", f"{command}: incorrect worker")
    require(result.get("command") == command, f"{command}: incorrect command")
    for field in ("inferenceMs", "processMs", "analysisRoundTripMs"):
        value = result.get(field)
        require(type(value) in (int, float) and value >= 0, f"{command}: invalid {field}")


def wait_for_worker(base):
    deadline = time.monotonic() + 60
    while True:
        try:
            result = post(base, "/v1/vision/custom/list")
            require(result.get("success") is True, "model list did not succeed")
            require(isinstance(result.get("models"), list), "models must be a JSON array")
            require(all(isinstance(name, str) for name in result["models"]), "model names must be strings")
            worker_metadata(result, "list-custom")
            return result
        except (OSError, ValueError, AssertionError) as exc:
            if time.monotonic() >= deadline:
                raise RuntimeError("CPU inference worker did not pass model-list contract") from exc
            time.sleep(2)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:32169")
    args = parser.parse_args()
    result = wait_for_worker(args.url)
    print(f"Custom model discovery passed ({len(result['models'])} models; no weights needed).")

    for route, expected in (
        ("/v1/vision/detection", "No File supplied for object detection."),
        ("/v1/vision/custom/IPcam-general", "No File supplied for custom object detection."),
    ):
        result = post(args.url, route, {"min_confidence": "0.4"})
        require(result.get("success") is False, f"{route}: missing-image request must fail")
        require(result.get("error") == expected, f"{route}: expected worker missing-image response")
        print(f"{route}: missing-image response passed.")

    for route, expected in (
        ("/v1/vision/custom/localvision-missing-model", "Custom model 'localvision-missing-model' not found."),
        ("/v1/vision/custom/a..b", "Invalid custom model name."),
    ):
        result = post(args.url, route, {"min_confidence": "0.4"}, image=TINY_PNG)
        require(result.get("success") is False, f"{route}: request for unavailable model must fail")
        require(result.get("error") == expected, f"{route}: expected '{expected}', got {result.get('error')!r}")
        print(f"{route}: model-name response passed.")

    wait_for_worker(args.url)
    print("Worker remained responsive after invalid inference requests.")


if __name__ == "__main__":
    main()
