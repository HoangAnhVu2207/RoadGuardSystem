"""Focused identity and promotion gate tests with no registry or GitHub writes."""
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError

from release_candidate import (compose_override, IMAGES, read_candidate, REPOSITORY,
                               require_anonymous_pull_denied, validate, WORKFLOW)
from verify_release_candidate import BASIC_JOBS, verify_run

SHA = 'a' * 40
AI_SHA = 'b' * 40
CI_RUN = 100
CI_ATTEMPT = 2


def manifest():
    return dict(schemaVersion=1, repository=REPOSITORY, workflowPath=WORKFLOW,
                gitSha=SHA, runId=CI_RUN, runAttempt=CI_ATTEMPT, platform='linux/amd64',
                aiSourceSha=AI_SHA, images={key: value + '@sha256:' + '3' * 64 for key, value in IMAGES.items()})


def run():
    return dict(id=CI_RUN, run_attempt=CI_ATTEMPT, repository={'full_name': REPOSITORY},
                head_repository={'full_name': REPOSITORY}, path=WORKFLOW, event='push',
                head_branch='develop', head_sha=SHA, status='completed', conclusion='success')


def jobs():
    names = list(BASIC_JOBS)
    names += [f'API lane {lane} (fixture)' for lane in range(1, 10)]
    names += [f'SQL integration lane {lane}' for lane in range(1, 11)]
    return [dict(name=name, conclusion='success') for name in names]


class CandidateTests(unittest.TestCase):
    def test_anonymous_access_must_be_explicitly_denied(self):
        with patch('release_candidate.urlopen') as open_token:
            with self.assertRaisesRegex(ValueError, 'Anonymous GHCR access'):
                require_anonymous_pull_denied(IMAGES['api'])
            for status in (401, 403):
                open_token.side_effect = HTTPError('https://ghcr.io/token', status, '', None, None)
                require_anonymous_pull_denied(IMAGES['api'])
            open_token.side_effect = HTTPError('https://ghcr.io/token', 503, '', None, None)
            with self.assertRaises(HTTPError):
                require_anonymous_pull_denied(IMAGES['api'])

    def test_digest_override_uses_same_image_for_api_and_maintenance(self):
        services = compose_override(validate(manifest(), SHA, AI_SHA))['services']
        self.assertEqual(services['api'], services['maintenance'])
        self.assertEqual(set(services), {'api', 'maintenance', 'minio', 'ai'})
        self.assertTrue(all(item['pull_policy'] == 'never' for item in services.values()))

    def test_wrong_repository_platform_or_gitlink_is_ineligible(self):
        for key, value in [('repository', 'another/repo'), ('platform', 'linux/arm64'),
                           ('aiSourceSha', '0' * 40), ('gitSha', '0' * 40), ('runId', True)]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                validate({**manifest(), key: value}, SHA, AI_SHA)

    def test_missing_role_or_unpinned_image_is_ineligible(self):
        for replacement in (None, IMAGES['api'] + ':latest', manifest()['images']['minio'],
                            IMAGES['api'] + '@sha256:' + 'z' * 64):
            data = manifest()
            if replacement is None:
                del data['images']['api']
            else:
                data['images']['api'] = replacement
            with self.subTest(reference=replacement), self.assertRaises(ValueError):
                validate(data, SHA)

    def test_pinned_file_rejects_changed_bytes_and_duplicate_fields(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'manifest.json'
            raw = json.dumps(manifest()).encode()
            path.write_bytes(raw)
            digest = hashlib.sha256(raw).hexdigest()
            self.assertEqual(read_candidate(path, SHA, AI_SHA, digest), manifest())
            path.write_bytes(raw + b'\n')
            with self.assertRaises(ValueError):
                read_candidate(path, SHA, AI_SHA, digest)
            path.write_bytes(b'{"gitSha":"duplicate",' + raw[1:])
            with self.assertRaises(ValueError):
                read_candidate(path, SHA)

    def test_only_successful_develop_push_can_promote(self):
        verify_run(run(), jobs(), SHA, CI_RUN, CI_ATTEMPT)
        for key, value in [('head_sha', '0' * 40), ('event', 'workflow_dispatch'),
                           ('head_branch', 'anh'), ('run_attempt', 1), ('conclusion', 'failure'),
                           ('path', '.github/workflows/other.yml'), ('conclusion', 'cancelled')]:
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                verify_run({**run(), key: value}, jobs(), SHA, CI_RUN, CI_ATTEMPT)

    def test_incomplete_failed_skipped_or_duplicate_lanes_are_ineligible(self):
        duplicates = deepcopy(jobs())
        duplicates[-1] = duplicates[-2]
        failed = deepcopy(jobs())
        failed[-1]['conclusion'] = 'failure'
        skipped = deepcopy(jobs())
        skipped[-1]['conclusion'] = 'skipped'
        for checks in (jobs()[:-1], duplicates, failed, skipped):
            with self.subTest(checks=checks[-1]), self.assertRaises(ValueError):
                verify_run(run(), checks, SHA, CI_RUN, CI_ATTEMPT)


if __name__ == '__main__':
    unittest.main()
