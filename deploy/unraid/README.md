# Unraid deployment templates

These are project-maintained template definitions, not an approved Community Applications listing.

| Template | Image | Default host port | CPU quota | Memory limit |
|---|---|---:|---:|---:|
| localvision-ai-cpu-trial.xml | CPU beta candidate 61640d6 by digest | 32175 | 2 | 4 GiB |
| localvision-ai-nightly.xml | ghcr.io/travmo/localvision-ai:nightly | 32169 | 2 | 4 GiB |
| localvision-ai-stable.xml.in | ghcr.io/travmo/localvision-ai:stable (not published) | 32168 | 4 | 8 GiB |

The stable definition is deliberately a non-installable draft (the .xml.in suffix keeps it outside normal XML template discovery). Do not rename or install it until stable publication is approved. The earlier pinned preview template remains unchanged for historical reproducibility.

## CPU candidate trial

The CPU trial template installs the same image manifest that passed [upgrade and restore-based rollback in CI](https://github.com/travmo/LocalVision-AI/actions/runs/48935815483). Install it as a separate container with a free host port and independent writable appdata. Point its read-only model mount at your existing ONNX model directory. Match the CPU quota and memory limit to the comparison container before measuring performance.

Confirm model discovery and actual detections in Explorer before routing any Blue Iris traffic to the trial. Check the models your Blue Iris setup uses, including custom models. During the workload trial, record request counts, failures, per-model latency, container memory and worker RSS over time, worker replacements, restarts, and OOM events. Record the trial duration and the exact image digest with your results. Preserve the existing endpoint so you can switch trial traffic back promptly.

## Nightly testing

- Current validated target: Linux x86-64 CPU-only Docker. No GPU passthrough or privileged mode.
- Choose a free host port; the container listens on TCP 32168. Do not change existing Blue Iris endpoints.
- Use a unique container name and unique appdata paths for configuration and modules. Never share writable appdata between running servers.
- Supply compatible, legally obtained ONNX custom models in the configured read-only model directory. The image does not include model weights.
- Configuration and telemetry archives persist at /etc/codeproject/ai. Installed module storage persists at /app/modules.
- The /tmp tmpfs is limited to 2 GiB and shares the container's memory budget; temporary files are not persistent.
- Keep the service on a trusted LAN. Do not expose the API to the internet.
- Updates are operator-controlled via Unraid. Nightly is a moving tag; record the exact image digest or preview commit tag before updating. Back up writable appdata with the container stopped before changing versions. For rollback, restore the previous image and compatible appdata backup.
- Existing installations are not migrated by these templates. Do not overwrite an existing production or development template.

## Acceptance before distribution

Test a fresh installation with separate appdata, confirm dashboard/API reachability, custom model discovery and inference, resource limits, restart persistence, and rollback. Verify anonymous package pulls where intended. Stable publication requires the release policy gates and explicit approval.

Community Applications submission is separate: use a dedicated public template repository if appropriate, provide its required metadata and support information, validate and scan via https://ca.unraid.net/submit, and resolve licensing eligibility first. The submission guidance calls for an OSI-approved repository license; the LocalVision AI application inherits SSPL-1.0, which is not OSI-approved. Do not relicense application code or imply approval. A separate template repository's license does not change the application's license or guarantee eligibility.
