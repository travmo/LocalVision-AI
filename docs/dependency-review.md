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

## Automated vulnerability inventory

The preview workflow now scans the exact exported candidate image with Trivy (action pinned to v0.36.0 commit ed142fd0673e97e23eac54620cfb913e5ce36c25, scanner v0.70.0). It verifies the archive checksum and source revision, scans OS and library vulnerabilities at all severities including unfixed findings, and retains JSON and a severity-count summary for 30 days. The scanner runs in a separate read-only job after candidate publication; it cannot write registry tags. A scanner failure fails the overall workflow, but does not undo publication of a nightly already pushed. Vulnerability counts are advisory until reviewed; no findings are suppressed and no automatic dependency upgrades are performed. Review actual result coverage and cross-check NuGet advisory data, particularly native dependencies. A successful scan is not a security clearance. Release approval must require a completed, reviewed scan for the exact candidate; do not rely on a green historical run predating this job. No private camera data or live user container is scanned.

## Initial image scan triage (2026-12-05)

Evidence: [candidate workflow 47536930733](https://github.com/travmo/LocalVision-AI/actions/runs/47536930733), revision 3cad222cb764b7abc51a468bb4082999f27967e7, security artifact localvision-security-3cad222cb764b7abc51a468bb4082999f27967e7 (artifact ID 15939798229). The complete Trivy JSON was inspected. Report: 59 package/advisory finding records, 32 unique IDs (29 medium, 3 low), 0 high or critical. All findings were associated with OS packages. Four .NET result targets contained package records but no reported vulnerabilities; multiple-root warnings limit confidence in coverage.

All seven records with a reported fix refer to the same advisory, CVE-2026-76642, across bsdutils, libblkid1, libmount1, libsmartcols1, libuuid1, mount and util-linux. Trivy identified the installed util-linux family as 1:2.39.3-9ubuntu6.6 and reported fix 2.39.3-9ubuntu6.7. The next Docker build requests targeted upgrades of these installed packages from the configured Ubuntu repositories; actual installed versions and fresh scan results must be verified. The remaining 52 finding records had no fix version in this particular report (not proof that no remediation exists). No findings were suppressed or marked irrelevant without evidence. Do not infer exploitability from severity or package presence alone.

Next: compare the post-refresh exact-image report, independently audit NuGet advisories and assess residual OS findings and runtime exposure. No inference library versions changed in this commit. Routine nightly builds remain testing-only; production and release tags remain untouched.

## OS patch verification and independent NuGet review

[Post-refresh workflow 47538112497](https://github.com/travmo/LocalVision-AI/actions/runs/47538112497), revision 821c8681aa0a8ec32bde50367f0225f9ba3914da: all candidate and scan checks passed. Trivy now reports 47 medium and 5 low findings (31 distinct advisory IDs), zero high/critical and zero reported fix versions. The seven previously fixable records disappeared. No inference dependencies were changed. Findings without a fix in this report still need periodic reassessment.

To address Trivy's multiple-root .NET manifest warnings, the Linux CPU build now independently queries NuGet's vulnerability data using the .NET 10 package-list CLI for both restored applications, including transitives, and stores full resolved package and advisory JSON. The security job compares these package/version identities against the runtime manifests extracted from the exact Docker candidate. A missing runtime identity fails the coverage check; additional build-only dependencies are distinguished. This supplements rather than replaces the image scan. The first run must be reviewed before claiming coverage or remediation. See [Microsoft NuGet auditing documentation](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages). No advisory is suppressed, and no runtime dependency version is changed by this audit.

### Audit CLI correction

[First independent audit run](https://github.com/travmo/LocalVision-AI/actions/runs/47540878715) failed in the package-list step before candidate build. Both project builds succeeded. The original step used `--source` together with `--vulnerable`, although the [documented .NET CLI](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-list) restricts that option to other listing modes and uses configured audit/package sources for vulnerability queries. Removed the unsupported combination and added component-labelled diagnostics, JSON parsing, and artifact retention on failure. The original stdout redirection prevented confirming the precise error message. The corrected run still needs validation; no failed audit has been treated as a clean result.

### CPU project evaluation correction

[Second audit run](https://github.com/travmo/LocalVision-AI/actions/runs/47541970426) confirmed the server's vulnerability query succeeded with no listed advisories. The module inventory query failed with "Unable to read a package reference ... Make sure that your project file and project.assets.json file are in sync by running restore." The module had been built and restored explicitly with `-p:GpuType=CPU`, but the package-list command reevaluated the project with the default Linux x86-64 CUDA selection. The module now respects an explicitly provided MSBuild GpuType property before applying automatic selection; the audit step supplies GpuType=CPU via its environment. Existing explicit CPU Docker builds and default automatic selection are intended to be unchanged. The cross-check also rejects warnings or errors in NuGet's JSON problems list rather than treating potentially incomplete results as clean. The corrected CI run must confirm matching image package coverage; no dependency versions were changed.

### Validated independent audit baseline (2026-12-05)

[Workflow 47543623984](https://github.com/travmo/LocalVision-AI/actions/runs/47543623984), revision fc86eab497ab021dfd3581c738ccff4ac53f9c59: telemetry, candidate and security-inventory jobs passed; Linux CPU baseline and Experimental CPU Docker workflows also passed. Server: 16 runtime records, 18 resolved, zero missing and zero NuGet advisory records. CPU module: 44 runtime records, 45 resolved, zero missing and zero advisory records. Counts are per-component package/version identities, not necessarily distinct across both components. Trivy: zero high/critical, 47 medium and 5 low findings (31 advisory IDs), no fix versions reported. These are results from the recorded databases and candidate only, not a blanket security clearance. Native component provenance and licensing, residual OS findings and supported dependency lifecycle remain review items.

## License evidence for the tested candidate (2026-12-05)

Inspected exact candidate dependency artifact [workflow 47567822085](https://github.com/travmo/LocalVision-AI/actions/runs/47567822085), revision 8f2a654f02825c76da225457a5823f7541cb0482, artifact 15953376527. It contains 60 component/package/version records (47 distinct package/version identities), 119 OS package/version records, 120 notice paths and .NET / ASP.NET Core 10.0.15. No ONNX/PT files were reported in the image. Package manifests include platform-specific dependencies that may not be physically shipped as native binaries on Linux.

The workflow now collects restored NuGet nuspecs, declared license metadata and license/notice files with SHA-256 hashes, and the exact image inventory retains installed copyright/license file contents as a compressed archive. The NuGet artifact covers the resolved graph (including build-only entries); existing identity comparison checks runtime manifest coverage. Missing metadata and oversized notice files are recorded for manual follow-up. These records are not a consolidated distribution notice, legal clearance, or verification that every applicable license obligation is met. Actual evidence collection needs CI validation, then manual review of licenses, native notices and OS corresponding-source obligations. Do not distribute model weights or enable release publication on the basis of this evidence alone. No runtime library or inference changes.

### Restored package evidence review

Inspected the collected NuGet artifact [47600254502](https://github.com/travmo/LocalVision-AI/actions/runs/47600254502), artifact 15966946064. License evidence collection and the Linux CPU baseline passed; candidate image validation was still running at review time. There are 49 distinct resolved package/version pairs: 41 declare MIT via a license expression, two ONNX Runtime packages contain MIT license files and Microsoft third-party notices, five SkiaSharp packages use legacy license URLs but contain MIT license text (four also carry third-party notices), and Microsoft.VisualStudio.Azure.Containers.Tools.Targets 1.21.0 contains a separate Microsoft EULA. Cross-check against the previous validated candidate's runtime inventory (8f2a654): all 47 runtime manifest identities are represented; Microsoft.NETCore.Platforms 3.1.9 and Container Tools Targets are resolved build-only entries in that inventory, not runtime manifest identities. Hardware.Info 101.0.0 declares MIT but the collected package has no standalone license or notice file; obtain its exact upstream copyright/license text before distribution. Review third-party native notices and OS source requirements separately.

The Docker build now preserves the package-authored nuspecs and available license/notice files for these 47 reviewed runtime manifest identities in /app/licenses/nuget, without copying build-only package materials or package binaries. The exact candidate inventory must match the recorded package/version list; dependency drift requires explicit license manifest review. This intentionally adds a dependency review gate, not a claim that all 47 entries ship native binaries or that metadata alone meets notice obligations. CI must verify the new image and the collection; OS copyright evidence from the preceding run is still pending. No inference or dependency version changes. Public beta publication remains locked pending review.
