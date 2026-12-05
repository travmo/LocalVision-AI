# LocalVision AI

LocalVision AI is an independently maintained, self-hosted AI inference server derived from CodeProject.AI Server. Development focuses on reliable local object detection, transparent resource monitoring and compatibility with existing CodeProject.AI clients such as Blue Iris.

![LocalVision AI logo](src/server/wwwroot/assets/localvision-mark.png)

> **Development preview:** The current validation target is Linux x86-64 Docker with CPU-based YOLOv5 ONNX object detection. Nightly images are for testing only. Beta and stable releases have not been approved or published.

## Features

- Local object detection using compatible user-supplied ONNX models.
- CodeProject.AI-compatible HTTP inference endpoints for the tested CPU module.
- Responsive dashboard and Explorer for desktop and mobile browsers.
- CPU, memory, inference latency and individual worker monitoring.
- Persistent telemetry history for up to 30 days, with CSV exports.
- Advisory worker memory growth analysis, without automatic restarts.
- Build identification, system information and limited diagnostic clipboard export.

## Supported scope

| Capability | Current status |
| --- | --- |
| Linux x86-64 Docker, CPU inference | Current validation target |
| Blue Iris | Maintainer-controlled deployment; long-term validation ongoing |
| Unraid | Project-maintained nightly template; fresh-install acceptance pending |
| GPU acceleration, ARM, native Windows/macOS | Not independently validated |
| Other upstream modules and multi-server mesh | Not independently validated |

No model weights are included. Obtain compatible models from a source whose license permits your intended use.

## Getting started

Read the [Docker installation and rollback guide](docs/install-docker.md) or the [Unraid template guide](deploy/unraid/README.md). Use independent test storage and a free host port. Do not redirect an existing production client until acceptance testing is complete.

The development image is published to [GitHub Container Registry](https://github.com/users/travmo/packages/container/package/localvision-ai). Package access depends on registry visibility and permissions.

## Release channels

- Nightly: automatically published after successful development validation; moving tag.
- Preview: commit-specific build; prefer its recorded digest for reproducibility.
- Beta and stable: planned, manually approved promotions; not currently available.

See the [release policy](docs/localvision-release-policy.md). Updates are operator-controlled. No automatic deployment or automatic worker restart is enabled by this project.

## Security and privacy

Use a trusted LAN or separately secured private network. Do not expose the dashboard or inference API directly to the internet. The current Docker configuration disables server internet access and mesh by default, but this is not a complete security or offline audit. Review diagnostic summaries before sharing; full reports and logs may contain private configuration or network details. Never upload private camera footage to public issues.

## Support and development

Report reproducible issues at [GitHub Issues](https://github.com/travmo/LocalVision-AI/issues). Include the build revision, container resource limits, relevant sanitized logs and reproduction steps. The dashboard System Info tab provides a limited copyable summary.

Active development is on [develop](https://github.com/travmo/LocalVision-AI/tree/develop). See the [Dockerfile](devops/docker-experimental/Dockerfile) and [validation workflow](.github/workflows/localvision-branding.yml) for corresponding build and testing instructions.

## Attribution and license

LocalVision AI is a modified fork, not an official CodeProject product. Original copyright and third-party notices remain applicable. The server is licensed under the [Server Side Public License, version 1](LICENCE.md); see [third-party notices](THIRD-PARTY-NOTICES.md), [original project](https://github.com/codeproject/CodeProject.AI-Server), [retained upstream README](docs/source-history/upstream-readme.md) and [source history](docs/source-history/README.md). Software is provided without warranty. Distribution review remains outstanding.
