# Runtime dependency and distribution review

Initial source review: December 5, 2026. Scope: the Linux x86-64 CPU-only candidate built by devops/docker-experimental/Dockerfile, not every inherited source module or other platform. This is a technical inventory and release checklist, not legal clearance.

## Source findings

| Component | Observed version or license | Follow-up |
|---|---|---|
| CodeProject.AI server and SDK | SSPL-1.0 (server project metadata and root LICENCE.md) | Retain notices; verify corresponding source and distribution obligations, including section 13 if offering the program as a service. |
| YOLOv5 .NET code | Module LICENSE retains Mentalstack MIT notice | Confirm provenance of other module code; retain notice. |
| ONNX Runtime CPU | Microsoft.ML.OnnxRuntime 1.32.0 | Upstream MIT; review exact-version native third-party notices and package files. |
| SkiaSharp family | 2.88.8 (including Linux native assets and desktop common) | Prioritize supported version/security review; confirm native third-party notices. |
| Hardware.Info | 101.0.0, NuGet metadata MIT | Verify package contents and redistribution notice. |
| Microsoft.Extensions / System packages | Numerous direct references at 9.0.0 | .NET 9 platform support ended Nov 10, 2026; review each package and plan tested upgrades. The container uses .NET 10, not .NET 9 runtime. |
| Azure Containers Tools Targets | 1.21.0 | Build-time dependency declaration; verify actual runtime inventory rather than assuming shipment. |
| Bootstrap | Inherited MIT notice | Verify exact bundled assets and versions, including dark theme provenance. |
| Swashbuckle | Inherited MIT notice; PackageReference commented out | Retain notice, determine whether any binaries actually ship. |
| Runtime base and OS packages | aspnet:10.0; libfontconfig1, libfreetype6, curl, procps and transitive packages | Inventory exact candidate; inspect OS copyright/source obligations. |
| Models | Dockerfile does not intentionally copy model weights | CI checks for ONNX/PT files under /app; other formats require separate review. User-supplied model licenses are separate. |

Sources: [server project](../src/server/Server.csproj), [SDK project](../src/SDK/NET/NET.csproj), [module project](../modules/ObjectDetectionYOLOv5Net/ObjectDetectionYOLOv5Net.csproj), [module notice](../modules/ObjectDetectionYOLOv5Net/LICENSE), [inherited notices](../THIRD-PARTY-NOTICES.md), [Dockerfile](../devops/docker-experimental/Dockerfile), [ONNX Runtime package](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.32.0), [upstream ONNX license](https://github.com/microsoft/onnxruntime/blob/main/LICENSE), [Hardware.Info package](https://www.nuget.org/packages/Hardware.Info/101.0.0), [SkiaSharp package](https://www.nuget.org/packages/SkiaSharp/2.88.8), [Microsoft support lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-and-net-core).

## Automated evidence

Candidate CI now captures runtime .deps.json manifests, resolved package records from both applications (including transitive entries), installed OS package versions, shared .NET runtime versions, selected runtime file paths and notice locations, and image ID/revision. The artifact is retained for 30 days; archive it with each release. It does not access the running production container. A missing inventory or unexpected ONNX/PT file under /app fails validation.

This is not a complete SPDX/CycloneDX SBOM, a license compliance scanner or a vulnerability scan. A deps.json manifest is evidence of dependency resolution, not proof every package binary is shipped. File names do not establish provenance or license terms; a notice path is not proof notices are complete. The image ID is not its registry manifest digest.

## Before public distribution

- Review the actual generated inventory and exact package license texts, including transitive NuGet/native libraries, OS dependencies and frontend assets. Preserve or add required notices, corresponding source or applicable offers. Do not simply label all dependencies MIT.
- Scan actual candidate image and resolved dependencies for known vulnerabilities; prioritize SkiaSharp and the older Microsoft package family. Test changes for inference accuracy and latency. No dependency versions were changed in this review.
- Record exact SDK/runtime base image digests and build dependency inputs for reproducibility. Floating base tags and apt resolution remain mutable.
- Confirm upstream artwork/name rights, SSPL distribution requirements, model provenance and Community Applications eligibility separately. Do not relicense upstream code.
- Preserve release-specific source, build scripts, dependency inventory, notices, digest and review record. Public release remains gated on completion and explicit approval.
