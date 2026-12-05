#!/usr/bin/env bash
# Run only on an isolated CI runner. Candidate must be digest-addressed.
set -euo pipefail
candidate=${1:?candidate digest reference required}
revision=${2:?candidate revision required}
baseline="ghcr.io/travmo/localvision-ai@sha256:bfe2cff4721fc5627ab8e0be98e0a929216977c200ea79c23eb1cfd241a73c51"
[[ "$candidate" =~ ^ghcr\.io/travmo/localvision-ai@sha256:[0-9a-f]{64}$ ]]
[[ "$revision" =~ ^[0-9a-f]{40}$ ]]
docker pull "$candidate"
docker pull "$baseline"
test "$(docker image inspect -f '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$candidate")" = "$revision"
test "$(docker image inspect -f '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$baseline")" = "1004490dd2c673b3fcb7ca6849a387d9beb8e502"
bash "$(dirname "$0")/test_docker_install.sh" "$candidate" "$baseline"
printf 'Rollback passed for revision %s, manifest %s\n' "$revision" "$candidate" >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
