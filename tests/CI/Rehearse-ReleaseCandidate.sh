#!/bin/bash
set -euo pipefail

# This fixture uses the production paths on a disposable GitHub-hosted VM only.
[[ "${GITHUB_ACTIONS:-}" = true && "${RUNNER_ENVIRONMENT:-}" = github-hosted && "$EUID" = 0 ]]
[[ "$(hostname)" != roadguardsystem ]]
for directory in /etc/roadguard /srv/roadguard /opt/roadguard; do
    [[ ! -e "$directory" && ! -L "$directory" ]]
done
baseline="$1" target="$2" manifest="$3"
[[ "$baseline" =~ ^[a-f0-9]{40}$ && "$target" =~ ^[a-f0-9]{40}$ && "$baseline" != "$target" ]]
[[ "$(git -c safe.directory="$PWD" rev-parse HEAD)" = "$target" ]]
workspace="$PWD"
RG_CODE="$workspace"
source deploy/server/common.sh
source deploy/server/release-images.sh
scratch="$(mktemp -d)"
trap 'if mountpoint -q /srv/roadguard/ai/worker; then umount /srv/roadguard/ai/worker; fi; if mountpoint -q /srv/roadguard; then umount /srv/roadguard; fi; rm -rf -- "$scratch"' EXIT
install -d -m 755 "$RG_RELEASES"
git init --quiet --bare "$RG_REPOSITORY"
git -c safe.directory="$workspace" --git-dir="$RG_REPOSITORY" fetch --quiet --no-tags --update-shallow \
    "$workspace" "$baseline:refs/heads/baseline" "$target:refs/heads/candidate"

# Use the actual rollback code from the previous release. Git contains only
# the two fixed SHAs needed by this test; the AI gitlinks are pinned separately.
extract_release "$baseline"
extract_release "$target"
old="$RG_RELEASES/$baseline"
new="$RG_RELEASES/$target"
export PYTHONPATH="$workspace/deploy/server"
python3 - <<'PY'
import secrets
import sys

import setup

password = 'Rg1!' + secrets.token_urlsafe(36)
values = iter(['release-rehearsal@example.test', 'Release rehearsal', password, password])
setup.read_terminal = lambda *_args, **_kwargs: next(values)
sys.argv = ['setup.py', '--host', '10.77.0.1']
setup.main()
PY
printf 'RG_BIND_IP=127.0.0.1\n' > "$RG_CONFIG/server.env"
mount --bind "$RG_DATA" "$RG_DATA"
RG_CODE="$new"
prepare_ai_assets
# Only the synthetic clip uses this mount. tmpfs reports the worker reserve without preallocating RAM.
mount -t tmpfs -o size=40g,uid=10001,gid=10001,mode=0750 tmpfs "$RG_DATA/ai/worker"
export RG_RELEASE="$target"
stage_release_images "$manifest" "$(sha256sum "$manifest" | cut -d' ' -f1)"

# The pilot is limited to identical migration source and no database restore.
git --git-dir="$RG_REPOSITORY" diff --exit-code "$baseline" "$target" -- RoadGuardSystem.Repositories/Migrations
RG_CODE="$old"
export RG_RELEASE="$baseline"
for service in api minio ai; do
    compose build "$service"
done
install -m 600 "$RG_CONFIG/maintenance.json" "$scratch/bootstrap.json"

exec 9>/run/lock/roadguard-server.lock
flock -n 9
export RG_LOCK_INHERITED=1
bash "$old/deploy/server/manage.sh" activate "$scratch/baseline.json" ''
before="$(bash "$old/deploy/server/manage.sh" migrations)"
test -n "$before"
bash "$old/deploy/server/manage.sh" backup-for-update "$baseline" "$scratch/backup"
backup="$(cat "$scratch/backup")"
(cd "$backup" && sha256sum --check --strict SHA256SUMS)
printf '%s\n' "$before" > "$backup/MIGRATIONS_BEFORE"
printf '%s\n' "$before" > "$backup/MIGRATIONS_TARGET"
printf '%s\n%s\n' "$baseline" "$target" > "$backup/TRANSITION"
SECONDS=0
bash "$new/deploy/server/manage.sh" activate "$backup/release.json" "$before" "$before"
python3 tests/CI/Smoke-ReleaseCandidate.py api "$scratch/bootstrap.json"
RG_CODE="$new"
export RG_RELEASE="$target"
compose exec -T ai python -c "$(cat tests/CI/Smoke-ReleaseCandidate.py)" ai "$(cat tests/fixtures/ai-worker-v1/admission.json)"
echo "Candidate activation: ${SECONDS}s"
python3 - "$backup/release.json" "$manifest" <<'PY'
import json
import sys
from pathlib import Path

receipt, candidate = (json.loads(Path(name).read_text()) for name in sys.argv[1:])
assert receipt['candidate'] == candidate
assert receipt['gitSha'] == candidate['gitSha']
assert len(receipt['imageIds']) == 4 and all(receipt['imageIds'].values())
assert receipt['appliedMigrations'] == []
PY
bash "$new/deploy/server/manage.sh" stop
SECONDS=0
bash "$new/deploy/server/manage.sh" start
echo "Candidate cold restart: ${SECONDS}s"

# Fail the host health check after all real containers are ready. The actual
# rollback below must bring back the previous Compose references and release.
mkdir "$scratch/fault"
printf '#!/bin/bash\ntouch "%s"\nexit 22\n' "$scratch/fault-observed" > "$scratch/fault/curl"
chmod 700 "$scratch/fault/curl"
if PATH="$scratch/fault:$PATH" bash "$new/deploy/server/manage.sh" start; then
    echo 'The injected health failure did not stop activation.' >&2
    exit 1
fi
test -f "$scratch/fault-observed"
SECONDS=0
bash "$new/deploy/server/manage.sh" rollback "$backup"
echo "Rollback to baseline: ${SECONDS}s"
test "$(readlink -f /opt/roadguard/current)" = "$old"
test "$(cat "$RG_CONFIG/active-release")" = "$baseline"
test "$(cat "$backup/ROLLED_BACK")" = "$baseline"
test "$(bash "$old/deploy/server/manage.sh" migrations)" = "$before"
bash "$old/deploy/server/manage.sh" status
RG_CODE="$old"
export RG_RELEASE="$baseline"
source "$old/deploy/server/release-manifest.sh"
for service in api ai minio sql; do
    expected="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["imageIds"][sys.argv[2]])' "$scratch/baseline.json" "$service")"
    test "$(service_image_id "$service")" = "$expected"
done

if [ -f "$new/deploy/server/rollback-pm13-display-codes.sql" ] &&
    [ ! -f "$old/deploy/server/rollback-pm13-display-codes.sql" ]; then
    # Confirm an old writer can still return the generated row version after rollback.
    sql() {
        compose exec -T sql /bin/bash -c 'export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"; exec /opt/mssql-tools/bin/sqlcmd -S localhost -U sa -N -C -d RoadGuard_Server -b -I'
    }
    sql <<'SQL'
DECLARE @id uniqueidentifier='73B70C41-289B-437B-B34F-7234AF3E8601';
DECLARE @type varchar(80)=(SELECT TOP (1) Code FROM dbo.DefectTypes ORDER BY Code);
INSERT dbo.Defects(Id,DefectTypeCode,Severity,Status)
 OUTPUT INSERTED.RowVersion VALUES(@id,@type,1,1);
IF EXISTS(SELECT 1 FROM dbo.DisplayCodes WHERE Kind='DEFECT' AND ObjectId=@id)
 THROW 51000, 'Legacy write unexpectedly ran the display code trigger', 1;
SQL
    sql < planning/development/RC4-PM13-Codes.sql
    sql <<'SQL'
IF NOT EXISTS(SELECT 1 FROM dbo.DisplayCodes WHERE Kind='DEFECT' AND ObjectId='73B70C41-289B-437B-B34F-7234AF3E8601')
 THROW 51000, 'Reapplying PM13 did not backfill the legacy write', 1;
IF OBJECTPROPERTY(OBJECT_ID(N'dbo.TR_DisplayCode_Defects'),N'ExecIsTriggerDisabled')<>0
 THROW 51000, 'PM13 did not reenable the display code trigger', 1;
SQL
fi
