"""Validate release image identity and produce the digest-only Compose override."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys

REPOSITORY = 'HoangAnhVu2207/RoadGuardSystem'
WORKFLOW = '.github/workflows/ci.yml'
PLATFORM = 'linux/amd64'
IMAGES = {
    'api': 'ghcr.io/hoanganhvu2207/roadguard-server-api',
    'ai': 'ghcr.io/hoanganhvu2207/roadguard-server-ai',
    'minio': 'ghcr.io/hoanganhvu2207/roadguard-server-storage',
}
SHA = re.compile(r'[0-9a-f]{40}')
DIGEST = re.compile(r'sha256:[0-9a-f]{64}')


def unique_fields(pairs):
    values = dict(pairs)
    if len(values) != len(pairs):
        raise ValueError('Duplicate JSON fields')
    return values


def validate(data, sha, ai_sha=None):
    if set(data) != {
        'schemaVersion', 'repository', 'workflowPath', 'gitSha', 'runId',
        'runAttempt', 'platform', 'aiSourceSha', 'images',
    }:
        raise ValueError('Unexpected release candidate fields')
    if (type(data['schemaVersion']) is not int or data['schemaVersion'] != 1
            or data['repository'] != REPOSITORY or data['workflowPath'] != WORKFLOW
            or not SHA.fullmatch(sha) or data['gitSha'] != sha
            or data['platform'] != PLATFORM
            or not SHA.fullmatch(data['aiSourceSha'])
            or (ai_sha is not None and data['aiSourceSha'] != ai_sha)):
        raise ValueError('Release candidate identity does not match')
    if any(type(data[key]) is not int or data[key] < 1 for key in ('runId', 'runAttempt')):
        raise ValueError('Invalid CI run identity')
    if set(data['images']) != set(IMAGES):
        raise ValueError('Expected exactly API, AI and MinIO')
    for service, repository in IMAGES.items():
        ref = data['images'][service]
        if not ref.startswith(repository + '@') or not DIGEST.fullmatch(ref.removeprefix(repository + '@')):
            raise ValueError(f'Invalid digest reference for {service}')
    return data


def read_candidate(path, sha, ai_sha=None, checksum=None):
    with Path(path).open('rb') as stream:
        raw = stream.read(8193)
    if len(raw) > 8192 or (checksum is not None and hashlib.sha256(raw).hexdigest() != checksum):
        raise ValueError('Release candidate checksum or size is invalid')
    return validate(json.loads(raw, object_pairs_hook=unique_fields), sha, ai_sha)


def compose_override(candidate):
    services = {name: {'image': ref, 'pull_policy': 'never'} for name, ref in candidate['images'].items()}
    services['maintenance'] = services['api'].copy()
    return {'services': services}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=('compose', 'references'))
    parser.add_argument('candidate')
    parser.add_argument('sha')
    parser.add_argument('--ai-sha')
    parser.add_argument('--checksum')
    args = parser.parse_args()
    candidate = read_candidate(args.candidate, args.sha, args.ai_sha, args.checksum)
    if args.command == 'compose':
        print(json.dumps(compose_override(candidate)))
    else:
        print('\n'.join(candidate['images'][name] for name in IMAGES))


if __name__ == '__main__':
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError, AttributeError):
        sys.exit('Release candidate rejected. Verify SHA, input checksum, CI and image digests.')
