#!/bin/bash
# Deploy only a reviewed SHA. May be staged separately from the old release.
set -euo pipefail
expected="${1:-}" target="${2:-}"
manifest="${3:-}" manifest_sha256="${4:-}"
[[ "$expected" =~ ^[0-9a-f]{40}$ && "$target" =~ ^[0-9a-f]{40}$ ]] &&
    { [[ $# == 2 ]] || [[ $# == 4 && "$manifest" = /* && "$manifest_sha256" =~ ^[0-9a-f]{64}$ ]]; } || {
    echo 'Usage: update-reviewed.sh EXPECTED_ACTIVE_SHA TARGET_SHA [VERIFIED_MANIFEST SHA256]' >&2; exit 2;
}
source_branch="${RG_SOURCE_BRANCH:-deploy}"
[[ "$source_branch" =~ ^[A-Za-z0-9._/-]+$ ]] || { echo 'Invalid source branch.' >&2; exit 2; }
current_code="$(readlink -f /opt/roadguard/current)"
test "$current_code" = "/opt/roadguard/releases/$expected"
test "$(cat "$current_code/REVISION")" = "$expected"
lock=/run/lock/roadguard-server.lock
if [ "${RG_BOOTSTRAP_REENTRY:-0}" = 1 ]; then
    RG_CODE="/opt/roadguard/releases/$target"
    test "$(cat "$RG_CODE/REVISION")" = "$target"
    [[ /proc/self/fd/9 -ef "$lock" ]] || { echo 'Missing inherited RoadGuard maintenance lock.' >&2; exit 1; }
else
    RG_CODE="$current_code"
fi
source "$RG_CODE/deploy/server/common.sh"
require_root
test "$(hostname)" = roadguardsystem
if [ "${RG_BOOTSTRAP_REENTRY:-0}" != 1 ]; then
    exec 9>"$lock"
fi
flock -n 9 || { echo 'Another RoadGuard operation is in progress.' >&2; exit 1; }
export RG_LOCK_INHERITED=1
unset RG_AI_RELEASE
test "$(cat "$RG_CONFIG/active-release")" = "$expected"
export RG_RELEASE="$expected"
if [ "$expected" = "$target" ]; then
    bash "$RG_CODE/deploy/server/manage.sh" status
    exit 0
fi

# No branch-tip deployment: fetch establishes provenance, target remains immutable.
git --git-dir="$RG_REPOSITORY" fetch origin "$source_branch"
git --git-dir="$RG_REPOSITORY" cat-file -e "$target^{commit}"
git --git-dir="$RG_REPOSITORY" merge-base --is-ancestor "$expected" "$target"
git --git-dir="$RG_REPOSITORY" merge-base --is-ancestor "$target" FETCH_HEAD

# Conservative baseline; this is not a claim that every build fits this budget.
available_kb="$(awk '/^MemAvailable:/ {print $2}' /proc/meminfo)"
test "$available_kb" -ge 4194304 || { echo 'Less than 4 GiB available RAM; defer deployment.' >&2; exit 1; }
if [[ -n "$manifest" ]]; then
    test "$source_branch" = deploy
    test "$(git --git-dir="$RG_REPOSITORY" rev-parse FETCH_HEAD)" = "$target"
    mountpoint -q "$RG_DATA" || { echo 'RoadGuard HDD is not mounted.' >&2; exit 1; }
    # Budget what backup actually copies, excluding historical backup archives.
    data_bytes="$(du -scx --block-size=1 "$RG_DATA"/{sql,objects,files,keys,ai} "$RG_CONFIG" | tail -1 | cut -f1)"
    docker_root="$(docker info --format '{{.DockerRootDir}}')"
    test -d "$docker_root"
    test "$(df -B1 --output=avail "$docker_root" | tail -1 | tr -d ' ')" -ge 8589934592 || {
        echo 'Insufficient space for the candidate image pull.' >&2; exit 1;
    }
else
    data_bytes="$(du -sx --block-size=1 "$RG_DATA" | cut -f1)"
fi
free_bytes="$(df -B1 --output=avail "$RG_DATA" | tail -1 | tr -d ' ')"
test "$free_bytes" -ge "$((data_bytes * 12 / 10 + 8589934592))" || {
    echo 'Insufficient conservative space budget for build and backup; no services stopped.' >&2; exit 1;
}
echo "Reviewed deployment: $expected -> $target"
extract_release "$target"
candidate="$RG_RELEASES/$target"

# The staged entrypoint first uses the active release's extractor. Re-enter
# from the target to load its composition and materialize its pinned AI assets.
if [ "${RG_BOOTSTRAP_REENTRY:-0}" != 1 ] && [ "$RG_CODE" != "$candidate" ]; then
    test -f "$candidate/deploy/server/update-reviewed.sh"
    exec env RG_BOOTSTRAP_REENTRY=1 \
        bash "$candidate/deploy/server/update-reviewed.sh" "$@"
fi

RG_CODE="$candidate"
source "$candidate/deploy/server/release-manifest.sh"
export RG_RELEASE="$target"
active_schema="$(applied_migrations)"
export RG_RELEASE="$expected"
test -n "$active_schema"
target_schema="$(find "$candidate/RoadGuardSystem.Repositories/Migrations" -maxdepth 1 \
    -type f -name '[0-9]*_*.cs' ! -name '*.Designer.cs' -printf '%f\n' | sed 's/\.cs$//' | LC_ALL=C sort)"
python3 "$candidate/deploy/server/release_manifest.py" --check-migrations \
    "$active_schema" "$target_schema" "${RG_VERIFIED_MIGRATION_RANGE:-}"
while IFS= read -r migration; do
    path="RoadGuardSystem.Repositories/Migrations/$migration"
    if ! git --git-dir="$RG_REPOSITORY" diff --quiet "$expected" "$target" -- "$path.cs" "$path.Designer.cs"; then
        echo "Applied migration differs between releases: $migration" >&2
        exit 1
    fi
done <<< "$active_schema"
if [[ -n "$manifest" ]]; then
    ai_configured || { echo 'The existing AI model and token must be verified for this rollout.' >&2; exit 1; }
    source "$candidate/deploy/server/release-images.sh"
    RG_RELEASE="$target" stage_release_images "$manifest" "$manifest_sha256"
    RG_RELEASE="$target" compose config --quiet
else
    [[ ! -e "$RG_CONFIG/release-images/$target.json" && ! -L "$RG_CONFIG/release-images/$target.json" ]] || {
        echo 'A pinned image candidate exists for this SHA. Supply the verified manifest.' >&2; exit 1;
    }
    prepare_ai_assets
    RG_CODE="$candidate" RG_RELEASE="$target" compose config --quiet
    # Only reuse an unchanged local service that is actually running the expected
    # image. Never reinterpret a registry-pinned release as a local build.
    reuse_service() {
        local service="$1" image="$2" container active
        shift 2
        [[ ! -e "$RG_CONFIG/release-images/$expected.json" ]] || return 1
        git --git-dir="$RG_REPOSITORY" diff --quiet "$expected" "$target" -- \
            .dockerignore deploy/server/compose.yaml "$@" || return 1
        container="$(RG_RELEASE="$expected" compose ps -q "$service")" || return 1
        [[ -n "$container" ]] || return 1
        active="$(docker inspect --format '{{.Image}}' "$container")" || return 1
        [[ "$active" == "$(docker image inspect --format '{{.Id}}' "$image:$expected")" ]] || return 1
        docker image tag "$active" "$image:$target"
    }
    services=(api)
    reuse_service minio roadguard/server-storage deploy/server/Dockerfile.Storage deploy/server/.dockerignore \
        deploy/server/Dockerfile.Storage.dockerignore || services+=(minio)
    reuse_service ai roadguard/server-ai deploy/server/Dockerfile.AI deploy/server/Dockerfile.AI.dockerignore \
        deploy/server/requirements-ai.lock deploy/server/ai-healthcheck.py AI/roadguard-ai-engine/src || services+=(ai)
    RG_CODE="$candidate" RG_RELEASE="$target" compose build "${services[@]}"
fi

# Snapshot the active release without starting candidate containers. Only
# activation may start them, after the backup and maintenance succeed.
backup_pointer="$(mktemp /run/roadguard-backup.XXXXXX)"
trap 'rm -f -- "$backup_pointer"' EXIT
if ! bash "$RG_CODE/deploy/server/manage.sh" backup-for-update "$expected" "$backup_pointer"; then
    echo 'Backup failed. Restarting the active release and preserving the partial backup.' >&2
    if ! bash "$current_code/deploy/server/manage.sh" start; then
        echo 'Active release health could not be verified after the backup failure.' >&2
    fi
    exit 1
fi
backup="$(cat "$backup_pointer")"
test -d "$backup"
test "$(cat "$RG_CONFIG/active-release")" = "$expected"
echo 'Backup completed. Activating the exact reviewed release.'
printf '%s\n' "$active_schema" > "$backup/MIGRATIONS_BEFORE"
printf '%s\n' "$target_schema" > "$backup/MIGRATIONS_TARGET"
printf '%s\n' "$expected" "$target" > "$backup/TRANSITION"
if ! bash "$candidate/deploy/server/manage.sh" activate "$backup/release.json" "$active_schema" "$target_schema"; then
    printf '%s\n' "$expected" "$target" 'ACTIVATION_FAILED' > "$backup/ACTIVATION_FAILED"
    if ! bash "$candidate/deploy/server/manage.sh" rollback "$backup"; then
        echo "Automatic rollback could not be verified. Inspect $backup." >&2
    fi
    exit 1
fi
test "$(cat "$RG_CONFIG/active-release")" = "$target"
printf '%s\n' "$target" > "$backup/ACTIVE"
echo "Deployment verified: $target"
