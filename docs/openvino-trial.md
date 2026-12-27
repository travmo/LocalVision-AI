# LocalVision AI Intel OpenVINO trial

The OpenVINO build targets Linux x86-64 with an Intel GPU available through a DRM render device. The original Unraid trial used an Intel UHD 630 and mapped only `/dev/dri/renderD128` into the container. The existing Docker build defaults to CPU. Use the separate OpenVINO target to build the GPU candidate locally.

```sh
docker build --target openvino -f devops/docker-experimental/Dockerfile -t localvision-openvino:trial .
```

Use a separate container, writable configuration and module directories, and a free host port. Pass the Intel render node as a device and mount the ONNX models read-only at `/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models`. By default the image expects one model each named `IPcam-general.onnx`, `IPcam-dark.onnx`, `IPcam-combined.onnx`, and `delivery.onnx`; `CPAI_OPENVINO_MODELS` (below) chooses fewer. The models are supplied by the operator. For comparison with the original Unraid trial, use two CPU cores and a 4 GiB memory limit.

The worker performs a synthetic inference through OpenVINO on every configured model before `GET /v1/vision/ready` returns HTTP 200. Until then, readiness and detection return HTTP 503. Validate real detections with all four models, confirm the active inference device and provider, and monitor per-model latency, requests, worker memory, restarts, and OOMs before using the rebuilt image for production traffic.

Hosted CI builds the candidate and checks that it remains unavailable without the required hardware and models. Hardware acceptance requires a separate Intel GPU trial. The OpenVINO build adds a pinned ONNX Runtime execution-provider wheel and Intel OpenCL packages. Review their distribution requirements and retain matching source and notices for the exact GPU image before publishing it.

## Keeping the GPU worker running

Everything in this section applies only to the OpenVINO image. CPU builds behave as before: no memory monitor, no request limit, and no automatic restarts.

### Choosing the models

| Variable | Default | Meaning |
| --- | --- | --- |
| `CPAI_OPENVINO_MODELS` | `IPcam-general,IPcam-dark,IPcam-combined,delivery` | Comma-separated custom models to load and warm on the GPU. Only these models are served. |

Each model on the GPU costs memory, so list only the models Blue Iris uses. For example, `CPAI_OPENVINO_MODELS=IPcam-combined` warms one model. Names are matched without regard to case. If any name in the list is invalid, the worker logs it and warms the defaults, so a typo never leaves a model out silently.

A request for a custom model that isn't in the list gets `Custom model 'x' is not one of the warmed GPU models (CPAI_OPENVINO_MODELS).` rather than loading it on the GPU mid-traffic. Standard detection (`/v1/vision/detection`) uses `IPcam-general` if it is warmed, otherwise the first model in the list.

### Memory protection

Memory is judged for the whole container, not just the detection worker. The server shares the same limit, and memory the Intel GPU driver allocates counts against the limit without appearing in the worker's own figures. The figure used is the container's working set: memory in use minus page cache the kernel can reclaim, the same number `docker stats` shows. cgroup v2 and v1 are both read.

Both the server and the worker sample it every 5 seconds and act in stages:

| Container memory | What happens |
| --- | --- |
| Below 70% | Normal operation. |
| 70% or more | A detailed memory line is logged at most once a minute. |
| 80% or more for 30 s | The server turns new detection requests away with HTTP 503 and `Retry-After: 1` until memory drops below 80%. |
| 85% or more for 30 s | The worker restarts itself (exit code 77), but only if it holds at least a quarter of the container's memory; otherwise restarting it wouldn't help, so it logs that and keeps going. |
| 92% or more on two readings in a row | The worker restarts itself at once (exit code 77). |

Turning requests away comes first so memory can settle without losing the warmed models. A restart is the last step.

| Variable | Default | Meaning |
| --- | --- | --- |
| `CPAI_MEMORY_ELEVATED_PERCENT` | `70` | Start logging detailed memory lines. |
| `CPAI_MEMORY_SHED_PERCENT` | `80` | Turn new requests away once this lasts. |
| `CPAI_MEMORY_RECOVER_PERCENT` | `85` | Restart the worker once this lasts. |
| `CPAI_MEMORY_EMERGENCY_PERCENT` | `92` | Restart the worker after two readings. |
| `CPAI_MEMORY_SUSTAIN_SECONDS` | `30` | How long (5 to 3600 s) the shed and restart levels must last. |
| `CPAI_MEMORY_PROTECTION` | on | `off` keeps the readings and logs but never turns requests away or restarts for memory. |
| `CPAI_MEMORY_REPORT_MINUTES` | `15` | Minutes (1 to 1440) between routine memory lines. |
| `CPAI_OPENVINO_MEMORY_PERCENT` | `0` (off) | The earlier worker-only check: restart (exit code 76) when the worker alone reaches this share of the limit. Superseded by the container check; kept for comparison. |

Percentages must be 1 to 99 and must rise in order. If they don't, all four defaults are used. Without a container memory limit there is nothing to measure against, so none of the memory levels apply.

### Request limit and disconnects

| Setting | OpenVINO default | Meaning |
| --- | --- | --- |
| `QueueProcessingOptions__MaxPendingRequests` | `16` | Detection requests that may be waiting or running at once. Over the limit, the server answers HTTP 503 with `Retry-After: 1` before reading the image, so a backlog can't build up in memory. `0` means no limit, which is the default for CPU builds. |

When a caller disconnects before its answer is ready, its request is dropped from the queue instead of being processed for nobody. Requests that time out (`QueueProcessingOptions__ResponseTimeout`, 30 s) are skipped the same way.

With one inference at a time, each takes roughly the GPU's latency, so 16 waiting requests are about 16 inferences behind. Lower the limit if Blue Iris sees answers about stale frames; raise it if bursts from many cameras get 503s while memory is low.

### Stalls and restarts

The worker sends one inference at a time to the GPU (`Parallelism` is set to 1 in the image). If one inference runs for more than `CPAI_OPENVINO_STALL_SECONDS` (default 30, range 5 to 600), the worker exits with code 75.

When the worker stops while it was serving requests, or fails to warm up at startup (for example because the GPU was busy or the worker crashed during warmup), the server logs why and starts it again after 5, 15, 30 or 60 seconds, then after 2 minutes and every 5 minutes after that until it warms up. A worker that ran for at least 10 minutes starts over from the shortest wait. Recovery stops when the module is stopped from the dashboard or the container is shutting down. Exit code 137 means the worker was killed, usually by the kernel's out-of-memory killer. Detection requests return HTTP 503 until the new worker has warmed its models.

### Telemetry

- **Worker log:** every routine memory line starts with `OpenVINO worker memory:` and shows the container's working set, limit, percentage, pressure level and reclaimable cache, plus the worker's resident memory, managed memory, GC heap size, fragmentation and full-collection count. Level changes are logged as `OpenVINO memory pressure: Normal -> High`.
- **Server log:** level changes are logged as `Container memory High: ...`, with a note when requests are being turned away.
- **Module status** (shown with the module on the dashboard): `WarmedModels`, `MemoryPressure`, `ContainerWorkingSetMiB`, `ContainerLimitMiB`, `ContainerMemoryPercent`, `WorkerResidentMiB`, `ManagedHeapMiB`, `Gen2Collections` and `GarbageCollector`.
- **`GET /v1/vision/ready`:** the health check uses only the status code. When ready, the body also carries the latest container memory reading, whether requests are being turned away, the request limit, and the last 20 unexpected worker exits, warmup failures and restarts, with exit-code explanations and how long the worker ran.

### Stability report

Open `http://<server>:<port>/stability.html` (also linked from the dashboard as **Stability**) for a soak-test view that fills itself in. It is built from data already kept in the data folder (`/etc/codeproject/ai`, your appdata mapping), so it survives container restarts:

- `telemetry-archive-v1/`: one-minute memory and request samples, written every 5 minutes and kept for 30 days. Memory is now the container's working set (usage minus reclaimable cache) where older samples only had usage.
- `stability-events-v1.jsonl`: server starts, unexpected worker exits with their exit codes, warmup failures, restarts, and memory load shedding. Requests answered 503 are counted per minute. The file is renamed to `.old` past 5 MB, and events older than 30 days are ignored.

The page shows one row per day (average and peak memory, peak percentage of the limit, requests, success rate, average latency, restarts, requests turned away), the events, and how each criterion stands: pass, fail, pending (not enough time yet) or manual (a Plex transcode, which the server can't see).

| Criterion | Passes when |
| --- | --- |
| Running time | 7 days since the server last started. A container restart restarts the test. |
| Worker restarts | No unexpected worker exits. |
| Out-of-memory kills | No exit code 137. |
| Memory below the elevated level | Peak working set stays under `CPAI_MEMORY_ELEVATED_PERCENT` (70%). |
| Memory level | The average over the last 24 hours is within 10% of the second day's (day one includes warm-up). Needs 3 days. |
| No requests turned away | No 503s from the memory monitor or the request limit. |
| Success rate | At least 99.9% of inference requests succeed. |

Days follow the container's `TZ` (Unraid passes yours). The same data is at `GET /v1/server/stability`, with `?format=csv` for a spreadsheet, `?days=` (1 to 30) for a different length of test, `?since=` (an ISO time) for a different start, and `?tz=` for another time zone.

### Garbage collector settings for benchmarking

The defaults are unchanged. Both the server and the worker log the GC settings they actually run with at startup, as reported by the .NET runtime, for example `Worker server GC, Interactive latency, GCConserveMemory=0, ...`.

The standard .NET variables apply to both processes, for example `DOTNET_gcServer=0` (workstation GC), `DOTNET_GCConserveMemory=5` (0 to 9; higher compacts more to save memory), or `DOTNET_GCHeapHardLimitPercent=0x32` (hexadecimal, here 50%). To change only the detection worker, prefix the variable with `CPAI_WORKER_`: `CPAI_WORKER_DOTNET_gcServer=0` starts the worker with `DOTNET_gcServer=0` and leaves the server alone. Only `DOTNET_GC*` settings pass through this way, and the server logs each one it applies.

To compare settings, run the same traffic for the same time with each, and compare the routine memory lines and the readiness endpoint's restart history.
