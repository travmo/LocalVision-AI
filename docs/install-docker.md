# Docker installation and rollback — development preview

This guide is for isolated testing, not migration of a working production server. The current image targets Linux x86-64 CPU inference. No model weights are included.

## Requirements

- Docker on a Linux x86-64 host, with a free TCP host port and sufficient resources.
- Compatible ONNX custom models obtained separately under appropriate licenses.
- Access to the GHCR package; authenticate with authorized credentials if required.
- A trusted LAN, without public port forwarding.

Start with two CPU cores and 4 GiB RAM for testing; actual needs depend on models and workload.

## Run a separate test container

The example uses port 32169 and independent directories. Change the host port if occupied. Do not reuse a live installation's writable directories.

```sh
mkdir -p "$HOME/localvision-nightly/data" "$HOME/localvision-nightly/modules" "$HOME/localvision-nightly/custom-models"
```

Place compatible models in the custom-models directory before inference testing.

### Getting a model

The image ships without model weights. Any YOLOv5 object detection model exported to ONNX at FP32 or FP16 precision works; the model's own class names are used when the export includes them.

- **Custom endpoint:** a file named `<name>.onnx` in custom-models is served at `/v1/vision/custom/<name>`. Blue Iris custom model names such as `ipcam-general` are matched regardless of case.
- **Standard endpoint:** `/v1/vision/detection` uses `yolov5m.onnx` (or `yolov5s.onnx`, `yolov5l.onnx`, `yolov5n.onnx` for the small, large and tiny sizes). When the image's bundled assets folder has no such file, the same name in custom-models is used, so one mounted folder can hold every model.
- **Exporting your own:** with the Ultralytics YOLOv5 repository, `python export.py --weights yolov5m.pt --include onnx` produces a compatible FP32 model. Pre-exported ONNX files from YOLOv5 releases are FP16 and also work. Review the license of any weights you use.

After adding a model, call `POST /v1/vision/custom/list` to confirm it is listed; no restart is needed. A model that cannot be loaded or run now returns an error naming the problem instead of "No objects found".

```sh
docker pull ghcr.io/travmo/localvision-ai:nightly
docker run -d --name localvision-nightly \
  --cpus=2 --memory=4g \
  --tmpfs /tmp:rw,nosuid,nodev,size=2g,mode=1777 \
  -e ASPNETCORE_TEMP=/tmp \
  -p 127.0.0.1:32169:32168 \
  -v "$HOME/localvision-nightly/data:/etc/codeproject/ai" \
  -v "$HOME/localvision-nightly/modules:/app/modules" \
  -v "$HOME/localvision-nightly/custom-models:/app/preinstalled-modules/ObjectDetectionYOLOv5Net/custom-models:ro" \
  ghcr.io/travmo/localvision-ai:nightly
```

This example binds to loopback for safety. For a separate Blue Iris host, deliberately bind to the Docker host's trusted LAN IP instead of 127.0.0.1 and configure firewall access. Do not expose the port publicly. The internal port remains 32168.

## Verify

```sh
curl -fsS http://127.0.0.1:32169/v1/server/status/ping
curl -fsS -X POST http://127.0.0.1:32169/v1/vision/custom/list
docker logs --tail 100 localvision-nightly
docker inspect -f '{{.State.Running}} {{.State.OOMKilled}} {{.RestartCount}}' localvision-nightly
```

Open the dashboard at http://127.0.0.1:32169 and Explorer at http://127.0.0.1:32169/explorer.html. Confirm the build revision, module status, model discovery, and successful test inference using nonprivate images. Resource measurements may take a minute to appear. Test a graceful restart and confirm that telemetry history persists.

For Blue Iris, use the test server address and host port only in an isolated test configuration. Validate detection behavior and latency before changing any production endpoint.

## Update and rollback

Record the exact image reference and digest before changing versions:

```sh
docker inspect -f '{{.Image}}' localvision-nightly
docker image inspect ghcr.io/travmo/localvision-ai:nightly --format '{{json .RepoDigests}}'
```

The second command describes the locally tagged image; verify it matches the running container image ID. Save the old image or retain its verified digest. Stop the test container gracefully, back up the independent writable directories, and record the run configuration. Pull the desired image and recreate the container using the same mounts and limits. Docker restart alone does not pull an updated image.

If validation fails, stop and remove only the test container, restore the compatible backup if needed, and recreate using the previous digest and recorded settings. Never delete production appdata. Test rollback before adopting any release.

## Unraid

See the [Unraid template guide](../deploy/unraid/README.md). Existing installations should not be overwritten by the new templates. Community Applications submission and stable availability remain pending.

## Troubleshooting

- Empty model list: check the file has a `.onnx` extension, read permissions and the exact custom-model mount.
- "Unable to load model" or "Detection failed": the message gives the reason. Use a YOLOv5 ONNX export at FP32 or FP16 precision.
- Port collision: choose a different host port, leaving the internal port unchanged.
- Missing historical telemetry: verify the configuration mount is persistent and writable.
- Slow inference: check resource allocation and worker status; do not assume a GPU is available.
- Share the limited System Info summary and sanitized logs, not full environment reports or private camera images.
