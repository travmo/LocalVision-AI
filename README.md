# LocalVision AI

**Self-hosted AI inference with real-time performance monitoring.**

LocalVision AI is a free-to-use, independently maintained fork of CodeProject.AI Server, focused on reliable local object detection, efficient resource use and compatibility with existing applications such as Blue Iris. Run inference on your own hardware and see how your server is performing.

![LocalVision AI logo](src/server/wwwroot/assets/localvision-mark.png)

**Tested on:** Linux x86-64 Docker with CPU-based YOLOv5 ONNX object detection.

**License:** Source-available under [SSPL-1.0](LICENCE.md); third-party components retain their respective licenses.

## Features

- **Local inference:** use compatible ONNX object detection models with CodeProject.AI-compatible HTTP endpoints.
- **Live dashboard and Explorer:** monitor your server and test detection from desktop or mobile browsers.
- **Performance insights:** track CPU, memory, inference latency and individual worker processes.
- **Historical telemetry:** retain up to 30 days of resource and inference measurements, with CSV export.
- **Memory growth monitoring:** identify sustained worker memory growth without automatically restarting workers.
- **Deployment diagnostics:** see build details, container limits and a copyable system summary.

## Get started

| Platform | Installation |
| --- | --- |
| Docker on Linux x86-64 | [Installation, configuration and rollback guide](docs/install-docker.md) |
| Unraid | [Project-maintained Docker templates](deploy/unraid/README.md) |

Development images are available through [GitHub Container Registry](https://github.com/users/travmo/packages/container/package/localvision-ai), subject to package access permissions. The `nightly` tag follows validated development builds; commit-specific preview images can be pinned by digest. Beta and stable release channels are planned.

## Current scope and known limitations

- Nightly builds are intended for testing. Blue Iris long-term stability validation, Unraid fresh-install acceptance and release review are ongoing.
- Bring compatible, legally obtained ONNX models; model weights are not bundled.
- GPU acceleration, ARM, native Windows/macOS, other inference modules and multi-server mesh have not been independently validated.
- Use a trusted LAN or secured private network. Do not expose the API directly to the internet. Updates remain operator-controlled.

See the [release policy](docs/localvision-release-policy.md) for detailed acceptance criteria.

## Support and development

Found an issue or have a suggestion? Open a [GitHub issue](https://github.com/travmo/LocalVision-AI/issues). Include your build revision, container resource limits, sanitized logs and steps to reproduce. The System Info tab includes a limited diagnostic summary; review it before sharing. Never post private footage, credentials or full environment reports.

Active development takes place on [develop](https://github.com/travmo/LocalVision-AI/tree/develop). See the [Dockerfile](devops/docker-experimental/Dockerfile) and [validation workflow](.github/workflows/localvision-branding.yml) for build and testing instructions.

## Attribution and license

LocalVision AI is an independent modified fork of [CodeProject.AI Server](https://github.com/codeproject/CodeProject.AI-Server), not an official CodeProject product. The server is licensed under the [Server Side Public License, version 1](LICENCE.md). The included YOLOv5 .NET module retains its [Mentalstack MIT notice](modules/ObjectDetectionYOLOv5Net/LICENSE); see [third-party notices](THIRD-PARTY-NOTICES.md) and the [dependency review](docs/dependency-review.md). Original copyright and license notices remain applicable. Software is provided without warranty.

The [upstream README](docs/source-history/upstream-readme.md) and [source history](docs/source-history/README.md) are retained for reference.
