"""Download and verify a release candidate before promotion or host handoff."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import subprocess
import tempfile
import zipfile

from release_candidate import IMAGES, read_candidate, REPOSITORY, require_anonymous_pull_denied, SHA, WORKFLOW

API = f'repos/{REPOSITORY}/actions'
BASIC_JOBS = {'Verify source contracts', 'Unit tests', 'API tests', 'SQL integration tests',
              'Publish verified release candidate'}
MANIFEST = 'release-candidate.json'


def gh_json(path):
    return json.loads(subprocess.check_output(['gh', 'api', path]))


def verify_run(run, jobs, sha, run_id, attempt):
    if (run['id'] != run_id or run['run_attempt'] != attempt
            or run['repository']['full_name'] != REPOSITORY
            or run['head_repository']['full_name'] != REPOSITORY
            or run['path'] != WORKFLOW or run['event'] != 'push' or run['head_branch'] != 'develop'
            or run['head_sha'] != sha or run['status'] != 'completed' or run['conclusion'] != 'success'):
        raise ValueError('CI must be a successful push to develop for the exact SHA and attempt')
    # Jobs from the exact run attempt: a partial rerun with missing lanes is ineligible.
    names = [job['name'] for job in jobs]
    api = sorted(int(match[1]) for name in names if (match := re.fullmatch(r'API lane ([0-9]+) \(.+\)', name)))
    sql = sorted(int(match[1]) for name in names if (match := re.fullmatch(r'SQL integration lane ([0-9]+)', name)))
    if (len(names) != 24 or not BASIC_JOBS.issubset(names) or api != list(range(1, 10))
            or sql != list(range(1, 11)) or any(job['conclusion'] != 'success' for job in jobs)):
        raise ValueError('The selected CI attempt is missing successful checks')


def read_artifact(run_id, attempt):
    artifacts = gh_json(f'{API}/runs/{run_id}/artifacts?per_page=100&name=release-candidate-{attempt}')
    candidates = [item for item in artifacts['artifacts'] if item['name'] == f'release-candidate-{attempt}']
    if len(candidates) != 1:
        raise ValueError('Expected one candidate artifact for this attempt')
    artifact = candidates[0]
    if artifact['expired'] or not 0 < artifact['size_in_bytes'] <= 65536:
        raise ValueError('The candidate artifact expired or has an unexpected size')
    raw = subprocess.check_output(['gh', 'api', f"{API}/artifacts/{int(artifact['id'])}/zip"])
    if 'sha256:' + hashlib.sha256(raw).hexdigest() != artifact['digest']:
        raise ValueError('The downloaded candidate archive digest is invalid')
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        if archive.namelist() != [MANIFEST] or archive.getinfo(MANIFEST).file_size > 8192:
            raise ValueError('Expected exactly one small candidate manifest')
        return archive.read(MANIFEST)


def verify_attestation(subject, sha):
    subprocess.run([
        'gh', 'attestation', 'verify', subject, '--repo', REPOSITORY,
        '--signer-workflow', f'{REPOSITORY}/{WORKFLOW}', '--source-ref', 'refs/heads/develop',
        '--source-digest', sha, '--deny-self-hosted-runners',
    ], check=True)


def verify_and_write(sha, ai_sha, run_id, attempt, output):
    if not SHA.fullmatch(sha) or not SHA.fullmatch(ai_sha) or min(run_id, attempt) < 1:
        raise ValueError('Expected full Git SHA, gitlink SHA, CI run ID and attempt')
    run = gh_json(f'{API}/runs/{run_id}/attempts/{attempt}')
    jobs = gh_json(f'{API}/runs/{run_id}/attempts/{attempt}/jobs?per_page=100')['jobs']
    verify_run(run, jobs, sha, run_id, attempt)
    raw = read_artifact(run_id, attempt)
    with tempfile.TemporaryDirectory(prefix='roadguard-candidate-') as temp:
        manifest = Path(temp) / MANIFEST
        manifest.write_bytes(raw)
        data = read_candidate(manifest, sha, ai_sha)
        if data['runId'] != run_id or data['runAttempt'] != attempt:
            raise ValueError('Manifest run identity does not match')
        verify_attestation(str(manifest), sha)
        for service, repository in IMAGES.items():
            require_anonymous_pull_denied(repository)
            verify_attestation('oci://' + data['images'][service], sha)
    with Path(output).open('xb') as stream:
        stream.write(raw)
    print(f'{hashlib.sha256(raw).hexdigest()}  {output}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('sha')
    parser.add_argument('ai_sha')
    parser.add_argument('run_id', type=int)
    parser.add_argument('attempt', type=int)
    parser.add_argument('output')
    args = parser.parse_args()
    try:
        verify_and_write(args.sha, args.ai_sha, args.run_id, args.attempt, args.output)
    except (ValueError, KeyError, OSError, TypeError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        parser.exit(1, f'Candidate verification failed: {error}\n')


if __name__ == '__main__':
    main()
