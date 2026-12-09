#!/bin/bash
set -euo pipefail

# Invoked only by the trusted develop push job, after all existing CI checks.
[[ "$GITHUB_REPOSITORY" = HoangAnhVu2207/RoadGuardSystem && "$GITHUB_REF" = refs/heads/develop ]]
[[ "$GITHUB_EVENT_NAME" = push && "$GITHUB_SHA" = "$(git rev-parse HEAD)" ]]
ai=AI/roadguard-ai-engine
gitlink="$(git rev-parse "HEAD:$ai")"
[[ "$gitlink" = "$(git -C "$ai" rev-parse HEAD)" ]]
mkdir -p "$RUNNER_TEMP/roadguard-candidate"
export RG_CANDIDATE_DIRECTORY="$RUNNER_TEMP/roadguard-candidate"
export RG_CANDIDATE_AI_SHA="$gitlink"
export PYTHONPATH=deploy/server PYTHONDONTWRITEBYTECODE=1

declare -A repositories=()
repository_list="$(python3 -c 'from release_candidate import IMAGES; print("\n".join(f"{service} {repository}" for service, repository in IMAGES.items()))')"
while read -r service repository; do
    repositories["$service"]="$repository"
done <<< "$repository_list"

require_private() {
    python3 -c 'import sys; from release_candidate import require_anonymous_pull_denied; require_anonymous_pull_denied(sys.argv[1])' "$1"
}

# A nonexistent package also denies anonymous tokens. Establish authenticated
# access using an empty image before sending sources or release image layers.
probe_context="$(mktemp -d "$RUNNER_TEMP/roadguard-registry-probe.XXXXXX")"
trap 'rm -rf -- "$probe_context"' EXIT
printf 'RoadGuard registry visibility probe\n' > "$probe_context/marker.txt"
printf 'FROM scratch\nCOPY marker.txt /marker.txt\n' > "$probe_context/Dockerfile"
for service in api ai minio; do
    repository="${repositories[$service]}"
    probe="$repository:registry-visibility-probe"
    require_private "$repository"
    if ! docker buildx imagetools inspect "$probe" >/dev/null 2>&1; then
        docker buildx build --platform linux/amd64 --provenance=false --sbom=false --push --tag "$probe" "$probe_context"
    fi
    docker buildx imagetools inspect "$probe" >/dev/null
    require_private "$repository"
done

# Match the Ubuntu release archive so unrelated handoff assets never enter the API build.
api_context="$(mktemp -d "$RUNNER_TEMP/roadguard-api-context.XXXXXX")"
trap 'rm -rf -- "$probe_context" "$api_context"' EXIT
git archive "$GITHUB_SHA" \
    .dockerignore Directory.Build.props global.json \
    RoadGuardSystem.API RoadGuardSystem.BusinessObjects RoadGuardSystem.DTOs \
    RoadGuardSystem.Repositories RoadGuardSystem.Services contracts/ai/fixtures/anh02 deploy/server \
    | tar -xf - -C "$api_context"

build() {
    local service="$1" dockerfile="$2" context="$3" digest
    local repository="${repositories[$service]}"
    local metadata="$RG_CANDIDATE_DIRECTORY/$service.json"
    require_private "$repository"
    docker buildx build --platform linux/amd64 --provenance=false --sbom=false --push \
        --file "$dockerfile" --metadata-file "$metadata" \
        --label "org.opencontainers.image.revision=$GITHUB_SHA" \
        --tag "$repository:sha-$GITHUB_SHA-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT" "$context"
    digest="$(jq -er '."containerimage.digest" | select(test("^sha256:[0-9a-f]{64}$"))' "$metadata")"
    printf '%s\n' "$repository@$digest" > "$RG_CANDIDATE_DIRECTORY/$service.ref"
    printf '%s  %s\n' "${digest#sha256:}" "$repository" >> "$RG_CANDIDATE_DIRECTORY/subjects.sha256"
    require_private "$repository"
    docker pull --platform linux/amd64 "$repository@$digest"
    [[ "$(docker image inspect --format '{{.Os}}/{{.Architecture}} {{index .Config.Labels "org.opencontainers.image.revision"}}' "$repository@$digest")" = "linux/amd64 $GITHUB_SHA" ]]
}

build api "$api_context/deploy/server/Dockerfile" "$api_context"
build ai deploy/server/Dockerfile.AI .
build minio deploy/server/Dockerfile.Storage deploy/server

api_image="$(cat "$RG_CANDIDATE_DIRECTORY/api.ref")"
ai_image="$(cat "$RG_CANDIDATE_DIRECTORY/ai.ref")"
minio_image="$(cat "$RG_CANDIDATE_DIRECTORY/minio.ref")"
docker run --rm --network none --entrypoint /bin/sh "$api_image" -ec \
    'test -s /app/RoadGuardSystem.eAPI.dll; dotnet --list-runtimes | grep -q Microsoft.AspNetCore.App; ffmpeg -version >/dev/null; ffprobe -version >/dev/null'
docker run --rm --network none --entrypoint python "$ai_image" -c \
    'import torch; from src.api.be_worker_runtime import create_app_from_env; assert torch.version.cuda is None'
docker run --rm --network none "$minio_image" --version

python3 - <<'PYTHON'
import json
import os
from pathlib import Path

from release_candidate import IMAGES, PLATFORM, REPOSITORY, WORKFLOW, validate

path = Path(os.environ['RG_CANDIDATE_DIRECTORY'])
sha = os.environ['GITHUB_SHA']
ai_sha = os.environ['RG_CANDIDATE_AI_SHA']
data = validate({
    'schemaVersion': 1,
    'repository': REPOSITORY,
    'workflowPath': WORKFLOW,
    'gitSha': sha,
    'runId': int(os.environ['GITHUB_RUN_ID']),
    'runAttempt': int(os.environ['GITHUB_RUN_ATTEMPT']),
    'platform': PLATFORM,
    'aiSourceSha': ai_sha,
    'images': {name: (path / f'{name}.ref').read_text().strip() for name in IMAGES},
}, sha, ai_sha)
(path / 'release-candidate.json').write_text(json.dumps(data, indent=2) + '\n')
PYTHON
