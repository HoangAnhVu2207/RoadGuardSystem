import unittest
from ci_scope import quick


class ScopeTests(unittest.TestCase):
    def test_fail_closed(self):
        for branch in ("develop", "main", "other"):
            self.assertFalse(quick(branch, ["README.md"]))
        for branch in ("anh", "deploy"):
            self.assertTrue(quick(branch, ["docs/handoff/pm29/maps.md"]))
            self.assertFalse(quick(branch, []))
            for path in ("migration.sql", "Auth.cs", ".github/workflows/ci.yml", "src/unknown.cs"):
                self.assertFalse(quick(branch, ["README.md", path]))
