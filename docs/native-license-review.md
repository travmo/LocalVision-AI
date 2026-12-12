# Beta native-library and source review (candidate 61640d6)

Engineering review for the first beta candidate. This is not legal advice or legal clearance. Its purpose is to make the legal review short by listing what ships, what each notice asks for, and where the matching source is kept.

## Candidate

- Revision: `61640d61f45e88910432f7c3ca88ed388ee040e0` (develop and main)
- Registry manifest: `sha256:3fc86a920407c80a972607d9652c721ee048a433e23d29b0039756fd7fcc3115`
- Image/config ID: `sha256:3b86e594933f43a25d9badff32acbdf520f9e279f4542dc1617147da04c503e0`
- Read-only beta promotion check as `0.1.0-beta.1`: [run 48935815483](https://github.com/travmo/LocalVision-AI/actions/runs/48935815483) passed, including upgrade and rollback. Nothing was published.

Compared with the frozen candidate f493fce, NuGet inventories are unchanged. Two Ubuntu source packages changed version (expat 2.6.1-2ubuntu0.9, icu 74.2-1ubuntu3.3). The earlier evidence in issue 1 therefore needed refreshing for this image.

## Native libraries that ship

| Package | Files in the image | Package license | Notice terms that go beyond attribution |
| --- | --- | --- | --- |
| Microsoft.ML.OnnxRuntime 1.32.0 | `libonnxruntime.so` and `libonnxruntime_providers_shared.so` for linux-x64 and linux-arm64 (module) | MIT | Eigen is MPL-2.0 and is compiled into the library. MPL 3.2 asks that recipients of the executable be told how to get the Source Code Form of the MPL files. Mbed TLS is Apache-2.0 or GPL-2.0-or-later; the Apache option applies. The notice also carries Microsoft's standard source offer and an LGPL reverse-engineering clause. The notice is package-wide and lists many GPU and tooling components that are not in the CPU build. |
| SkiaSharp.NativeAssets.Linux 2.88.8 | `libSkiaSharp.so` for linux-x64, linux-musl-x64, linux-arm and linux-arm64 (server and module) | MIT | The GIF decoder is MPL-1.1 / GPL-2.0 / LGPL-2.1 (recipient's choice); under MPL-1.1 the source of those files must be available. FreeType is FTL or GPL-2.0; the FTL option asks for a credit in documentation. Others are BSD, MIT, Apache-2.0, libpng, IJG and zlib style. |

Both packages' license and notice files are already copied into the image under `/app/licenses/nuget`. The non-x64 files ship too and are covered by the same notices and sources.

## Where the matching source is kept

All of these are CI artifacts kept for 90 days. They are evidence, not the long-term hosting the checklist asks for.

| Source | Run | Kept until |
| --- | --- | --- |
| Ubuntu sources for this image: all 84 source packages verified against signed indices and DSC checksums, plus the exact project source archive | [48948255641](https://github.com/travmo/LocalVision-AI/actions/runs/48948255641) | 2027-03-12 |
| ONNX Runtime pinned build dependencies from `cmake/deps.txt` at commit fab30a4, each checked against its pinned SHA-1, including Eigen | [48947369085](https://github.com/travmo/LocalVision-AI/actions/runs/48947369085) | 2027-03-12 |
| ONNX Runtime, SkiaSharp, Skia and depot_tools at their exact commits | [48878481566](https://github.com/travmo/LocalVision-AI/actions/runs/48878481566) | 2027-03-11 |
| Skia's bundled expat, FreeType, libjpeg-turbo, libpng, libwebp, zlib and piex at pinned commits | [47715215633](https://github.com/travmo/LocalVision-AI/actions/runs/47715215633) | 2027-03-06 |

glibc 2.39-0ubuntu8.12 and libzstd 1.5.5+dfsg2-2build1.1 come from the base image and were already superseded in the Ubuntu archive when the image was built, so their sources were taken from the 2026-12-06 snapshot.

## Proposed long-term source hosting (needs a decision)

Attach a corresponding-source bundle to the GitHub release for each beta, built by a workflow from the artifacts above with a SHA-256 manifest and the notices. Release assets cost users nothing, last as long as the release, and sit next to the release notes that point to the image. Add a short source notice in the image and README that names the release page, which also covers MPL's requirement to tell recipients where the source is.

An alternative is pushing the bundle to GHCR as an OCI artifact next to the image. That keeps source and image in one registry but is less familiar to most users.

## Other findings

- Five carried Ubuntu packages have newer versions available: glibc (8.13), libzstd (2ubuntu0.1), gcc-14, gnupg2 and tar. The Dockerfile does not upgrade base-image packages. Whether to add an upgrade step is a separate change, because it changes the candidate and its evidence.

## Still open

- Legal confirmation that the approach above meets the SSPL, GPL/LGPL (Ubuntu), MPL and FTL terms.
- Choosing and building the long-term source hosting.
- The other beta gates in issue 1: operator acceptance with existing Blue Iris models, a stability trial and explicit publication approval.
