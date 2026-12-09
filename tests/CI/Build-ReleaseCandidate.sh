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

# Match the Ubuntu release archive so unrelated handoff assets never enter the API build.
api_context="$(mktemp -d "$RUNNER_TEMP/roadguard-api-context.XXXXXX")"
trap 'rm -rf -- "$api_context"' EXIT
git archive "$GITHUB_SHA" \
    .dockerignore Directory.Build.props global.json \
    RoadGuardSystem.API RoadGuardSystem.BusinessObjects RoadGuardSystem.DTOs \
    RoadGuardSystem.Repositories RoadGuardSystem.Services contracts/ai/fixtures/anh02 deploy/server \
    | tar -xf - -C "$api_context"

build() {
    local service="$1" package="$2" dockerfile="$3" context="$4" digest
    local repository="ghcr.io/hoanganhvu2207/$package"
    local metadata="$RG_CANDIDATE_DIRECTORY/$service.json"
    docker buildx build --platform linux/amd64 --provenance=false --sbom=false --push \
        --file "$dockerfile" --metadata-file "$metadata" \
        --label "org.opencontainers.image.source=https://github.com/$GITHUB_REPOSITORY" \
        --label "org.opencontainers.image.revision=$GITHUB_SHA" \
        --tag "$repository:sha-$GITHUB_SHA-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT" "$context"
    digest="$(jq -er '."containerimage.digest" | select(test("^sha256:[0-9a-f]{64}$"))' "$metadata")"
    printf '%s\n' "$repository@$digest" > "$RG_CANDIDATE_DIRECTORY/$service.ref"
    printf '%s  %s\n' "${digest#sha256:}" "$repository" >> "$RG_CANDIDATE_DIRECTORY/subjects.sha256"
    docker pull --platform linux/amd64 "$repository@$digest"
    [[ "$(docker image inspect --format '{{.Os}}/{{.Architecture}} {{index .Config.Labels "org.opencontainers.image.revision"}}' "$repository@$digest")" = "linux/amd64 $GITHUB_SHA" ]]
}

build api roadguard-server-api "$api_context/deploy/server/Dockerfile" "$api_context"
build ai roadguard-server-ai deploy/server/Dockerfile.AI .
build minio roadguard-server-storage deploy/server/Dockerfile.Storage deploy/server

api_image="$(cat "$RG_CANDIDATE_DIRECTORY/api.ref")"
ai_image="$(cat "$RG_CANDIDATE_DIRECTORY/ai.ref")"
minio_image="$(cat "$RG_CANDIDATE_DIRECTORY/minio.ref")"
docker run --rm --network none --entrypoint /bin/sh "$api_image" -ec \
    'test -s /app/RoadGuardSystem.eAPI.dll; dotnet --list-runtimes | grep -q Microsoft.AspNetCore.App; ffmpeg -version >/dev/null; ffprobe -version >/dev/null'
docker run --rm --network none --entrypoint python "$ai_image" -c \
    'import torch; from src.api.be_worker_runtime import create_app_from_env; assert torch.version.cuda is None'
docker run --rm --network none "$minio_image" --version

PYTHONPATH=deploy/server python - <<'PYTHON'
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
