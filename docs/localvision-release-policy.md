# LocalVision AI release policy (proposed, 2026-11-30)

LocalVision AI is an independently maintained modified fork of CodeProject.AI Server. The inherited SSPL v1 license and third-party notices remain applicable. This document describes the intended release process, not a declaration of production readiness.

## Channels

- Development: feature branches, automated checks, no deployment or registry promotion.
- Preview: explicitly selected, tested commit; immutable commit-specific image tag and recorded digest. Opt-in only. No automatic installation.
- Stable: explicitly approved, versioned release, published only after acceptance checks and rollback rehearsal.

The first branded preview is currently build-and-test only. Do not enable public publishing under a new package name until the distribution license review and name availability review are complete. Owner-only private previews may be stored in the private registry for personal use. Existing telemetry and development tags are not stable releases.

## Release gates

1. Server and module builds, SDK and backend regression tests, dashboard tests, Docker smoke tests.
2. Browser review of dashboard and Explorer in light/dark modes and narrow/wide viewports.
3. Retain upstream copyright, legal notices and license texts; verify applicable licenses for bundled dependencies, module code and any distributed model weights. Provide exact corresponding source for distributed image, including build scripts and documented modifications.
4. Preserve Blue Iris API routes, JSON response shapes, port and existing configuration paths during branding transition.
5. Repeat comparative workload tests for inference-affecting changes. Target no failed requests, mean latency regression <=5%, P95 regression <=10%, unchanged tested detection labels. Label consistency alone is not accuracy validation.
6. Complete synthetic stability trial for the telemetry baseline, verify real Blue Iris workload, monitor memory and I/O, and verify no unexpected restarts or OOM events. Confirm the selected release candidate separately.
7. Record version, commit, image digest, changes, known limitations and a tested rollback procedure. Keep the previous working image and back up configuration before any production migration.

## Version and update policy

Keep the existing server/API version and internal identifiers until compatibility is established. Preview builds carry a commit-specific OCI version label; independent semantic release numbering will be chosen before the first stable release. No floating latest tag or upstream automatic update checks for previews. Updates remain operator-controlled via Docker/Unraid.

## Privacy and scope

Keep inference local and avoid sending camera test images or private footage to the public repository. Dashboard branding changes must not alter inference, model files or live container configuration. External module resources and remaining dependencies require separate review; removing dashboard analytics is not a claim of a complete offline/privacy audit.

## Repository migration (2026-11-30)

Active development now takes place at https://github.com/travmo/LocalVision-AI (private, independent repository). The previous public fork at https://github.com/travmo/CodeProject.AI-Server remains available for earlier distributed builds. Do not delete it or remove their corresponding source. Private previews are for personal use only until a compliant corresponding-source distribution mechanism is established. Owner-only private registry previews are now authorized after successful validation; public distribution and automatic deployment remain disabled.

Private preview images use `ghcr.io/travmo/localvision-ai:preview-<commit SHA>` only. Verify package visibility is private before use; do not grant third-party access before the licensing review is complete. Prefer digest-pinned deployment, and keep Unraid authentication read-only. No floating tags or automatic installation.
