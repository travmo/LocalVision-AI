# LocalVision AI release policy (proposed, 2026-11-30)

LocalVision AI is an independently maintained modified fork of CodeProject.AI Server. The inherited SSPL v1 license and third-party notices remain applicable. This document describes the intended release process, not a declaration of production readiness.

## Channels

- Development: feature branches, automated checks, no deployment or registry promotion.
- Preview: explicitly selected, tested commit; immutable commit-specific image tag and recorded digest. Opt-in only. No automatic installation.
- Nightly: moving tag published after successful develop CI; testing only.
- Beta: manually approved candidate, versioned and moving tags pointing to the exact validated digest.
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

Active development takes place at https://github.com/travmo/LocalVision-AI. The repository was recreated on December 2, 2026 to protect commit email privacy. Corresponding source for previously distributed images is preserved through the mappings in [source-history](source-history/README.md). Distribution license review remains outstanding. Automatic deployment remains disabled.

Preview images use `ghcr.io/travmo/localvision-ai:preview-<commit SHA>` only. Package visibility is managed separately in GitHub. Prefer digest-pinned deployment; public packages can be pulled without authentication. The experimental image contains no bundled model weights. Nightly is a moving development tag; beta and stable are manually promoted moving tags. No latest tag or automatic installation.

## Manual promotion infrastructure

The promotion workflow is read-only by default. It requires the full validated develop revision, independently recorded GHCR manifest digest, version and target channel. Publication requires the explicit approval phrase and the matching GitHub environment. Configure required reviewers and restrict environment deployment branches before enabling publication; the workflow cannot enforce repository environment protection settings itself. GitHub manual dispatch requires the workflow to exist on the default branch. Synchronizing reviewed source to main enables read-only validation from main or develop; publication requests are intentionally rejected by an explicit workflow step until release approval protections are configured and reviewed. Removing that safeguard requires a separate reviewed change. Do not publish release tags merely because the source is available on main.

The script checks successful candidate CI and exact registry manifest bytes; it publishes the existing manifest without rebuilding. Stable additionally requires the current beta digest. The image's embedded build metadata remains that of the original build (e.g. nightly), not the deployment tag. Version tags refuse an existing different digest; registry administrators or concurrent external writers can still change tags, so use digest pinning for immutable deployments. The two registry tag updates are not atomic; retry the same inputs if only the version tag was written. No beta or stable release is authorized by this infrastructure alone. Manual release gates, licensing review, fresh-install and rollback testing remain required.

## Validation cadence

Every develop candidate still must pass build and regression tests, dashboard/API smoke tests, fresh bind-mount installation, same-image container recreation, telemetry persistence and runtime dependency inventory before nightly publication. Cross-version upgrade and backup-based rollback run separately each Monday at 11:31 UTC against the currently published nightly resolved to its digest, or on manual dispatch. A scheduled failure is a release-review blocker, not an automatic rollback or deletion of a nightly tag. GitHub scheduled workflows may be delayed or disabled by repository inactivity.

Manual release validation additionally runs the full cross-version rollback test against the exact requested manifest digest after checking candidate CI and registry metadata. Publication remains explicitly disabled pending approved release protections; once enabled, it must depend on successful exact-candidate validation. The baseline is the pinned previously validated 1004490 image. Refresh it deliberately as supported upgrade paths change. Neither scheduled nor manual validation touches a user's server. These workflows must be synchronized to the default branch before scheduled execution and normal manual dispatch are available.

## Security evidence

Before beta or stable promotion, review the exact candidate's vulnerability inventory artifact, including high/critical and unfixed findings, scanner coverage, dependency notices and any documented exceptions. Routine nightlies remain available for testing while findings are triaged; the separate scanner job is report-only for vulnerabilities, and scanner execution errors fail the workflow after candidate publication. Publication protections remain locked. A successful scan does not substitute for manual security and distribution review.

### Enforced security evidence gate

The promotion helper now rejects candidate runs unless the telemetry, candidate and security-inventory jobs all passed and nonempty, unexpired dependency, NuGet and security artifacts exist for the requested revision. This prevents older green CI runs predating the security checks from qualifying. The gate verifies presence and job completion, not reviewer sign-off or artifact contents; manual review of findings and exact-image identity remains required. Expired evidence requires a fresh validated candidate. Publication remains explicitly locked, and exact-digest rollback validation remains mandatory.

## Private-network deployment and Blue Iris compatibility (2026-12-05)

The intended product is a trusted-LAN, single-operator inference server, primarily used by Blue Iris. Local inference, resource stability, backwards-compatible API behavior, installation/rollback and distribution licensing take priority over adding general-purpose user accounts or mandatory authentication. Maintain existing defense-in-depth controls and do not expose the server publicly. Optional management authentication is deferred; direct LAN clients are not authenticated by the browser-origin guard.

Nightly Docker validation now also exercises the live CPU worker through the Blue Iris-compatible POST model-list route, checks the model-list metadata and JSON shape, verifies the standard and custom detection routes reject a multipart request missing its image with the expected worker error, and confirms the worker remains responsive. These checks do not load any model or verify successful inference, accuracy or latency. A separately validated candidate with locally supplied compatible ONNX weights and representative nonprivate images remains required for beta acceptance. Keep production pinned during its stability trial; do not trigger deployment or publication from CI.

### Shutdown validation correction

In [workflow 47567108914](https://github.com/travmo/LocalVision-AI/actions/runs/47567108914), the new Blue Iris contract checks all passed (model discovery, both missing-image responses, worker responsiveness). The subsequent telemetry shutdown test failed: Docker used its full 45-second stop timeout and the archive directory did not exist. The worker logs show queue communication failing during shutdown. The server permits up to 60 seconds for hosted-service shutdown, but the test allowed only 45. Register the telemetry archive after module and mesh services so its final flush runs before those services' shutdown waits, and give isolated CI containers 75 seconds to stop (host budget plus margin). Explicitly require exit code zero and no OOM before checking the archive; do not bypass the existing archive, resource or persistence assertions. The worker shutdown behavior still needs investigation if orderly exit fails or remains slow. This correction does not change inference code or the production container.

### Bounded host shutdown

Host shutdown now passes the host cancellation token into module cleanup and uses a five-second maximum wait for Quit acknowledgement, up to five seconds of configured cleanup grace (returns earlier if the worker exits), then the existing forced-exit fallback with a bounded five-second exit wait. Ordinary module stop/restart actions retain their previous wait behavior, and normal inference queue timeouts remain unchanged. Telemetry continues to flush before module shutdown. CI records container stop duration, checks the host-specific path, and retains clean exit and archive assertions. These are bounded wait stages, not a guarantee of a fixed total shutdown time; process termination, host and other services can contribute additional time. A timed-out quit can still require forced termination; this is not a fix to worker/HTTP listener shutdown ordering. CI and real-world validation remain required. No production change.
