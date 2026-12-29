"""Runs the retry steps of the release workflows against stub command-line tools."""

import json
import os
import re
import subprocess
import tempfile
import textwrap
import unittest
from pathlib import Path

WORKFLOWS = Path(__file__).resolve().parents[2] / ".github" / "workflows"
DIGEST = "sha256:" + "a" * 64
TAG_RACE = f'Error: failed to perform "Tag" on destination: {DIGEST}: not found'

MACOS = {"name": "Native build (osx-arm64)", "conclusion": "cancelled", "runner_name": ""}
DONE = {"name": "Native build (linux-x64)", "conclusion": "success", "runner_name": "runner"}
SKIPPED = {"name": "Promote verified release", "conclusion": "skipped", "runner_name": None}


def step_script(workflow: str, name: str) -> str:
    """The `run` block of the step called `name`."""
    text = (WORKFLOWS / workflow).read_text(encoding="utf-8")
    step = text.split(f"- name: {name}\n", 1)[1]
    block = step.split("run: |\n", 1)[1]
    lines = re.match(r"(?:(?: {10}.*)?\n)+", block).group()
    return textwrap.dedent(lines)


class StubbedStep(unittest.TestCase):
    def run_step(self, script: str, stubs: dict[str, str], **env: str):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            tools = root / "bin"
            tools.mkdir()
            for tool, body in {"sleep": "", **stubs}.items():
                path = tools / tool
                path.write_text(f'#!/bin/bash\necho "{tool} $*" >> "$CALLS"\n{body}\n', encoding="utf-8")
                path.chmod(0o755)
            calls = root / "calls"
            calls.touch()
            result = subprocess.run(
                ["bash", "-e", "-c", script],
                cwd=root,
                env={**os.environ, "PATH": f"{tools}:{os.environ['PATH']}", "CALLS": str(calls), **env},
                capture_output=True,
                text=True,
                check=False,
            )
            return result, calls.read_text(encoding="utf-8").splitlines()


class ChartTagRaceTests(StubbedStep):
    def promote(self, push: str, tag: str):
        script = step_script("release.yml", "Promote the exact image, chart, and release assets")
        # From the push to the digest check, which the rest of the step needs.
        # macOS ships bash 3.2, without the lowercase expansion.
        script = script.replace("${GITHUB_REPOSITORY_OWNER,,}", "owner")
        script = "set -euo pipefail\nroot=.\n" + script[script.index("push_status=0") : script.index("mkdir chart-check")]
        return self.run_step(
            script + 'echo "digest=$chart_digest"\n',
            {"helm": push, "oras": tag},
            VERSION="0.1.0",
        )

    def test_a_push_that_succeeds_never_tags(self):
        result, calls = self.promote(f"echo 'Digest: {DIGEST}'", "exit 1")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(f"digest={DIGEST}", result.stdout)
        self.assertEqual([call.split()[0] for call in calls], ["helm"])

    def test_the_pushed_digest_is_tagged_once_the_registry_shows_it(self):
        result, calls = self.promote(
            f"echo '{TAG_RACE}' >&2; exit 1", '[ "$(grep -c ^oras "$CALLS")" -ge 3 ] || exit 1'
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(f"digest={DIGEST}", result.stdout)
        self.assertEqual(sum(call.startswith("helm") for call in calls), 1)
        self.assertEqual(calls[-1], f"oras tag ghcr.io/owner/charts/perf-sentinel-hub@{DIGEST} 0.1.0")

    def test_a_digest_that_never_shows_fails(self):
        result, calls = self.promote(f"echo '{TAG_RACE}' >&2; exit 1", "exit 1")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(sum(call.startswith("oras") for call in calls), 12)

    def test_another_push_error_fails_at_once(self):
        result, calls = self.promote("echo 'Error: denied' >&2; exit 1", "exit 0")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("denied", result.stdout)
        self.assertEqual([call.split()[0] for call in calls], ["helm"])


class MacosRerunTests(StubbedStep):
    def reruns(self, *jobs: dict, attempt: int = 1) -> bool:
        script = step_script("rerun-macos.yml", "Rerun when only the macOS build is missing, for want of a runner")
        result, calls = self.run_step(
            script,
            {"gh": """[ "$1" = api ] && printf '%s' "$JOBS"; exit 0"""},
            JOBS=json.dumps({"jobs": jobs}),
            RUN_ID="7",
            ATTEMPT=str(attempt),
            GITHUB_REPOSITORY="owner/hub",
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.waits = [call for call in calls if call.startswith("sleep")]
        return "gh run rerun 7 --failed --repo owner/hub" in calls

    def test_a_macos_build_without_a_runner_is_rerun(self):
        self.assertTrue(self.reruns(MACOS, DONE, SKIPPED))
        self.assertTrue(self.reruns({**MACOS, "name": "Reproduce and smoke native (osx-arm64)"}, DONE))

    def test_the_wait_grows_to_an_hour(self):
        for attempt, seconds in ((1, 600), (5, 600), (6, 3600), (23, 3600)):
            with self.subTest(attempt=attempt):
                self.assertTrue(self.reruns(MACOS, DONE, attempt=attempt))
                self.assertEqual(self.waits, [f"sleep {seconds}"])

    def test_any_other_outcome_is_left_alone(self):
        for job in (
            {**MACOS, "runner_name": "GitHub Actions 7"},
            {**MACOS, "conclusion": "failure"},
            {**MACOS, "name": "Native build (win-x64)"},
        ):
            with self.subTest(job=job):
                self.assertFalse(self.reruns(job, DONE))
        self.assertFalse(self.reruns(MACOS, {**DONE, "conclusion": "failure"}))
        self.assertFalse(self.reruns(DONE, SKIPPED))


if __name__ == "__main__":
    unittest.main()
