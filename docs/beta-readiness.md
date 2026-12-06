# CPU beta readiness checkpoint — 2026-12-05

Scope: Linux x86-64 CPU, trusted LAN, predominantly Blue Iris. This is a development checkpoint, not a release approval. Do not publish beta/stable or change the production container.

## Observed development-container acceptance

The operator supplied dashboard screenshots and a performance report for nightly revision `7989627d5b3dce5dbf7c1e2de8b839a072063d61` on December 5, 2026. The development container was online after recreation, with a two-core quota and 4 GiB memory limit. The operator's report recorded 41 completed vision requests, 41 successes, zero failures, 208.8 ms overall mean response, 465.6 MiB container memory, 141.1 MiB server-process memory, 102 MiB worker RSS and zero observed worker replacements at about three minutes of monitoring uptime.

| Model | Requests | Failures | Mean response (ms) | Maximum (ms) |
|---|---:|---:|---:|---:|
| delivery | 16 | 0 | 203.8 | 328 |
| IPcam-combined | 14 | 0 | 196.4 | 304 |
| IPcam-dark | 6 | 0 | 176.2 | 296 |
| IPcam-general | 5 | 0 | 298.6 | 421 |

The dashboard appearance was reviewed in dark mode; current-session counters and earlier resource history were visible after recreation. This is direct evidence of successful requests for four locally supplied models and resource history display across the update, not a controlled comparative benchmark, detection accuracy test, proof of a leak-free worker, or evidence that a later digest was tested locally. No private screenshot, host address, camera image or model weights are included in this repository record.

## Automated candidate evidence

[Preview validation 47606786781](https://github.com/travmo/LocalVision-AI/actions/runs/47606786781) and [Linux CPU baseline 47606786786](https://github.com/travmo/LocalVision-AI/actions/runs/47606786786) passed at revision `228a13968a27a7fb69cca6f3a86ebc155284ae72`. The published nightly digest in that run was `sha256:76fb2d27d4fb5f18c0fa09dfa726806c493a391a3f76753e8f2bb74826e0bfe5`. The subsequent changes since the operator-tested revision concern inventory and documentation, but the release candidate itself must still be validated. Dependency inventory: 47 distinct runtime NuGet package/version pairs, 119 OS binary packages, 84 OS source package/version pairs, all resolved copyright paths present. See [dependency review](dependency-review.md). No release promotion is authorized.

## Remaining acceptance gates

- Release distribution: verify corresponding-source availability and compliant distribution mechanism for exact OS/native dependencies; verify all outstanding attribution and source obligations, including applicable obligations for the bundled non-x64 native libraries (Popper tagged upstream license now verified; see dependency review), retain release-specific evidence, and obtain approval before distribution. Do not represent evidence collection as legal clearance.
- Functional acceptance: use the existing local benchmark utility on representative nonprivate images and local model files to compare candidate with a known baseline under comparable resources. Verify prediction labels, confidence, bounding boxes and error behavior; check latency targets in the release policy. No images need to leave the user's LAN.
- Stability: continue the pinned production observation without restarting it. Inspect uptime, failures, OOM, restarts and memory trends over the planned trial; separately test the selected candidate. Investigate slow orderly shutdown if still observed; existing CI confirms clean server exit and archive preservation but logs show worker shutdown may be forced.
- Installation and rollback: verify exact-candidate digest and fresh-install/restore-based rollback in isolated CI; verify the Unraid test template with actual supplied models before claiming compatibility. Browser review of light mode, Explorer and mobile remains pending for this candidate.
- Publication: leave beta/stable promotion locked pending explicit approval and documented environment protections. Do not make claims of public-internet safety, support for other platforms, or fully offline optional integrations.

Routine automated work should focus on actual blockers or reproducible regression tests, not repeat completed evidence collection. If a gate depends on the operator or legal review, record the dependency and continue independent work only where it is useful. See [release policy](localvision-release-policy.md).

## Benchmark evidence improvements

[Workflow 47610593968](https://github.com/travmo/LocalVision-AI/actions/runs/47610593968) passed at d8142eb2b7994925a87a87f72a26857de5264774. The isolated CPU container shutdown took 23 seconds with clean exit and telemetry preservation; a previous CI run at cdd2e394 took about 48 seconds. These are individual runs, not a controlled shutdown benchmark. All three workflows passed.

The local benchmark now records SHA-256 identities of input images per model (not their contents or filenames), records the timeout and rejects success responses with malformed prediction arrays or labels. The comparison tool requires matching image hashes and timeout, complete phase/model coverage and at least one warmup; older reports without this evidence must be regenerated for release comparisons. Added automated comparison tests. This does not verify model weight identity, prediction geometry, confidence accuracy or comparable host/resource conditions, and no actual workload benchmark has been performed by this change. Keep reports local if hashes or other metadata are sensitive. Production remains unchanged.

## Detection quality regression framework

Added [local detection quality testing](model-quality-testing.md) with an offline manifest of positive and negative image cases and per-label count bounds. The evaluator sends frames to an explicitly selected private-IP test endpoint, refuses redirects and proxies, and reports model/case pass/fail without embedding images. Tests cover false positives, missed expected labels, malformed confidence/geometry and endpoint restrictions. No private test images, ground-truth benchmark results, or model weights are included. CI validates the evaluator logic, not actual model accuracy; real labelled samples and comparative testing remain required. No inference, production or Blue Iris configuration change.
