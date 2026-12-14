# LocalVision AI Intel OpenVINO trial

The OpenVINO build targets Linux x86-64 with an Intel GPU available through a DRM render device. The original Unraid trial used an Intel UHD 630 and mapped only `/dev/dri/renderD128` into the container. The existing Docker build defaults to CPU. Use the separate OpenVINO target to build the GPU candidate locally.

```sh
docker build --target openvino -f devops/docker-experimental/Dockerfile -t localvision-openvino:trial .
```

Use a separate container, writable configuration and module directories, and a free host port. Pass the Intel render node as a device and mount the ONNX models read-only at `/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models`. The image expects one model each named `IPcam-general.onnx`, `IPcam-dark.onnx`, `IPcam-combined.onnx`, and `delivery.onnx`; the models are supplied by the operator. For comparison with the original Unraid trial, use two CPU cores and a 4 GiB memory limit.

The worker performs a synthetic inference through OpenVINO on every required model before `GET /v1/vision/ready` returns HTTP 200. Until then, readiness and detection return HTTP 503. Validate real detections with all four models, confirm the active inference device and provider, and monitor per-model latency, requests, worker memory, restarts, and OOMs before using the rebuilt image for production traffic.

Hosted CI builds the candidate and checks that it remains unavailable without the required hardware and models. Hardware acceptance requires a separate Intel GPU trial. The OpenVINO build adds a pinned ONNX Runtime execution-provider wheel and Intel OpenCL packages. Review their distribution requirements and retain matching source and notices for the exact GPU image before publishing it.
