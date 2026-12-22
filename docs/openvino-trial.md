# LocalVision AI Intel OpenVINO trial

The OpenVINO build targets Linux x86-64 with an Intel GPU available through a DRM render device. The original Unraid trial used an Intel UHD 630 and mapped only `/dev/dri/renderD128` into the container. The existing Docker build defaults to CPU. Use the separate OpenVINO target to build the GPU candidate locally.

```sh
docker build --target openvino -f devops/docker-experimental/Dockerfile -t localvision-openvino:trial .
```

Use a separate container, writable configuration and module directories, and a free host port. Pass the Intel render node as a device and mount the ONNX models read-only at `/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models`. The image expects one model each named `IPcam-general.onnx`, `IPcam-dark.onnx`, `IPcam-combined.onnx`, and `delivery.onnx`; the models are supplied by the operator. For comparison with the original Unraid trial, use two CPU cores and a 4 GiB memory limit.

The worker performs a synthetic inference through OpenVINO on every required model before `GET /v1/vision/ready` returns HTTP 200. Until then, readiness and detection return HTTP 503. Validate real detections with all four models, confirm the active inference device and provider, and monitor per-model latency, requests, worker memory, restarts, and OOMs before using the rebuilt image for production traffic.

Hosted CI builds the candidate and checks that it remains unavailable without the required hardware and models. Hardware acceptance requires a separate Intel GPU trial. The OpenVINO build adds a pinned ONNX Runtime execution-provider wheel and Intel OpenCL packages. Review their distribution requirements and retain matching source and notices for the exact GPU image before publishing it.

## Keeping the GPU worker running

The GPU worker sends one inference at a time to the GPU. While it runs, a watchdog checks every 5 seconds:

- If one inference has run for more than 30 seconds, the worker exits with code 75.
- If the worker's memory reaches 80% of the container's memory limit, it exits with code 76, before the kernel's out-of-memory killer stops it mid-request.
- Every 15 minutes it logs `OpenVINO worker memory: N MiB`, which shows whether memory climbs or holds level.

`CPAI_OPENVINO_STALL_SECONDS` (5 to 600) and `CPAI_OPENVINO_MEMORY_PERCENT` (1 to 99, or 0 to turn the memory check off) change these limits.

When the worker stops while it was serving requests, for any reason, the server logs its exit code and starts it again after 5, 15, 30 or 60 seconds, then after 2 minutes and every 5 minutes after that until it warms up. Exit code 137 means the worker was killed, usually by the out-of-memory killer. Detection requests return HTTP 503 until the new worker has warmed all four models.
