#!/bin/bash
# The operator supplies a manifest already verified by verify_release_candidate.py.
# Verify the handoff checksum, Git identity, registry digest and platform before downtime.

stage_release_images() (
    set -euo pipefail
    umask 077
    local manifest="$1" checksum="$2" gitlink pending refs ref observed store target_file
    [[ "$checksum" =~ ^[0-9a-f]{64}$ ]] || exit 2
    mountpoint -q "$RG_DATA" || { echo 'RoadGuard HDD is not mounted.' >&2; exit 1; }
    gitlink="$(git --git-dir="$RG_REPOSITORY" rev-parse "$RG_RELEASE:$RG_AI_SUBMODULE")"
    store="$RG_CONFIG/release-images"
    install -d -m 700 "$store"
    [[ ! -L "$store" && "$(stat -c '%u %a' "$store")" = '0 700' ]] || exit 1
    target_file="$store/$RG_RELEASE.json"
    pending="$(mktemp "$store/.candidate.XXXXXX")"
    trap 'rm -f -- "$pending"' EXIT
    head -c 8193 -- "$manifest" > "$pending"
    refs="$(python3 "$RG_CODE/deploy/server/release_candidate.py" references "$pending" "$RG_RELEASE" \
        --ai-sha "$gitlink" --checksum "$checksum")"
    if [[ -e "$target_file" || -L "$target_file" ]]; then
        [[ ! -L "$target_file" ]] && cmp -s "$pending" "$target_file" || {
            echo 'This release SHA already has a different image candidate.' >&2
            exit 1
        }
    fi
    while IFS= read -r ref; do
        docker pull --platform linux/amd64 "$ref"
        observed="$(docker image inspect --format '{{.Os}}/{{.Architecture}} {{index .Config.Labels "org.opencontainers.image.revision"}}' "$ref")"
        [[ "$observed" = "linux/amd64 $RG_RELEASE" ]] || {
            echo 'Pulled image identity differs from the approved candidate.' >&2
            exit 1
        }
    done <<< "$refs"
    mv -T "$pending" "$target_file"
)
