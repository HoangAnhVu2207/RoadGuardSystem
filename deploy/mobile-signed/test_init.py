import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('signed_init', Path(__file__).with_name('init.py'))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class PrivateStateTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name) / 'state'
        self.catalog = Path(self.temp.name) / 'accounts.json'
        self.catalog.write_text(json.dumps({'Actors': [{'Id': '00000000-0000-0000-0000-000000000001',
                                                      'Key': 'crew-a', 'Email': 'crew@example.test', 'Role': 4}]}))
        self.env = {'RG_SIGNED_OWNER': 'a' * 32, 'RG_SIGNED_STORAGE_PUBLIC': 'http://10.0.2.2:19194'}

    def tearDown(self):
        for path in Path(self.temp.name).rglob('*'):
            if path.is_file():
                path.chmod(0o600)
        self.temp.cleanup()

    def test_repeat_preserves_private_credentials_and_config(self):
        module.initialize(self.root, self.catalog, self.env)
        before = {p.name: p.read_bytes() for p in self.root.iterdir()}
        module.initialize(self.root, self.catalog, self.env)
        self.assertTrue(before == {p.name: p.read_bytes() for p in self.root.iterdir()})
        config = json.loads((self.root / 'config.json').read_text())
        self.assertEqual('http://10.0.2.2:19194', config['MinioStorage']['PublicEndpoint'])
        self.assertFalse(config['RoadGuardDatabase']['InitializeOnStartup'])

    def test_unowned_partial_directory_is_never_adopted(self):
        self.root.mkdir()
        marker = self.root / 'other-data'
        marker.write_text('preserve')
        with self.assertRaises(ValueError):
            module.initialize(self.root, self.catalog, self.env)
        self.assertEqual('preserve', marker.read_text())

    def test_other_owner_or_storage_endpoint_cannot_overwrite(self):
        module.initialize(self.root, self.catalog, self.env)
        for changed in [dict(self.env, RG_SIGNED_OWNER='b' * 32),
                        dict(self.env, RG_SIGNED_STORAGE_PUBLIC='http://10.0.2.2:19195')]:
            with self.assertRaises(ValueError):
                module.initialize(self.root, self.catalog, changed)

    def test_invalid_host_port_or_owner_is_rejected_before_state_creation(self):
        for endpoint in ['http://10.0.2.2.evil.test:19194', 'http://10.0.2.2:99999',
                         'https://production.example.test', 'http://10.0.2.2:19194/path']:
            with self.assertRaises(ValueError):
                module.initialize(self.root, self.catalog, dict(self.env, RG_SIGNED_STORAGE_PUBLIC=endpoint))
        with self.assertRaises(ValueError):
            module.initialize(self.root, self.catalog, dict(self.env, RG_SIGNED_OWNER='invalid'))
        self.assertFalse(self.root.exists())

    def test_incomplete_existing_credentials_fail_closed(self):
        module.initialize(self.root, self.catalog, self.env)
        (self.root / 'accounts.private.json').chmod(0o600)
        (self.root / 'accounts.private.json').unlink()
        with self.assertRaises(ValueError):
            module.initialize(self.root, self.catalog, self.env)


if __name__ == '__main__':
    unittest.main()
