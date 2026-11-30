# LocalVision AI release policy (proposed, 2026-11-30)

LocalVision AI is an independently maintained modified fork of CodeProject.AI Server. The inherited SSPL v1 license and third-party notices remain applicable. This document describes the intended release process, not a declaration of production readiness.

## Channels

- Development: feature branches, automated checks, no deployment or registry promotion.
- Preview: explicitly selected, tested commit; immutable commit-specific image tag and recorded digest. Opt-in only. No automatic installation.
- Stable: explicitly approved, versioned release, published only after acceptance checks and rollback rehearsal.

Validated branded preview builds are stored in GHCR under commit-specific tags. The source repository is public; package visibility is separately controlled. Complete distribution license and name availability review before making the package available to third parties. Existing telemetry and development tags are not stable releases.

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

Active development now takes place at https://github.com/travmo/LocalVision-AI (public, independent repository). The previous public fork at https://github.com/travmo/CodeProject.AI-Server remains available for earlier distributed builds. Do not delete it or remove their corresponding source. The public repository supplies the build source at the exact OCI revision. A complete dependency and license review is still outstanding. Registry uploads after validation are authorized; automatic deployment remains disabled.

Preview images use `ghcr.io/travmo/localvision-ai:preview-<commit SHA>` only. Package visibility is managed separately in GitHub. Prefer digest-pinned deployment; public packages can be pulled without authentication. The experimental image contains no bundled model weights. No floating tags or automatic installation.
