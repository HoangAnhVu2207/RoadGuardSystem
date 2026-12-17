"""Only skip full suites for known low-risk branch pushes."""
import os
import re
import subprocess


def quick(branch, paths):
    return branch in ("anh", "deploy") and bool(paths) and all(
        re.fullmatch(r"(?:docs/handoff/[^\n]+\.(?:md|json|yaml)|README\.md|tests/RoadGuardSystem.ApiTests/Projects/StaffMembershipReadHttpTests\.cs)", path)
        for path in paths
    )


def scope():
    base = os.environ.get("BEFORE", "")
    if os.getenv("GITHUB_EVENT_NAME") != "push" or not re.fullmatch("[0-9a-f]{40}", base) or int(base, 16) == 0:
        return "full"
    if os.getenv("GITHUB_REF_NAME") not in ("anh", "deploy"):
        return "full"
    try:
        git = lambda *args: subprocess.check_output(["git", *args], text=True).strip()
        if git("rev-list", "--parents", "-1", "HEAD").split()[1:] != [base]:
            return "full"
        paths = git("diff", "--no-renames", "--name-only", "-z", base, "HEAD").rstrip("\0").split("\0")
        return "quick" if quick(os.environ["GITHUB_REF_NAME"], paths) else "full"
    except (subprocess.CalledProcessError, UnicodeError):
        return "full"


if __name__ == "__main__":
    print("mode=" + scope())
