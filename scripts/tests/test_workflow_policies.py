"""Static policy checks on the release/recovery workflows (text-based; no YAML library needed).

They fail when someone removes a guard added by the 2026-12-17 production-readiness audit.
"""
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github" / "workflows"


def read(name: str) -> str:
    return (WORKFLOWS / name).read_text(encoding="utf-8")


def job_block(text: str, job: str) -> str:
    match = re.search(rf"^  {re.escape(job)}:\n(.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)", text, re.S | re.M)
    assert match, f"job {job} not found"
    return match.group(1)


class VpsReleaseWorkflowTests(unittest.TestCase):
    text = read("vps-release.yml")

    def test_only_started_by_hand(self):
        triggers = re.search(r"^on:\n(.*?)^\S", self.text + "\nx", re.S | re.M).group(1)
        self.assertIn("workflow_dispatch:", triggers)
        for forbidden in ("push:", "pull_request", "schedule:", "workflow_run:"):
            self.assertNotIn(forbidden, triggers)

    def test_build_and_deploy_need_the_source_check(self):
        self.assertIn("verify_release_source.py", job_block(self.text, "verify-source"))
        self.assertRegex(job_block(self.text, "build"), r"needs:\s*verify-source")
        self.assertRegex(job_block(self.text, "deploy"), r"needs:\s*\[verify-source, build\]")

    def test_nothing_is_pushed_before_the_source_check(self):
        self.assertNotIn("docker push", job_block(self.text, "verify-source"))
        self.assertNotIn("packages: write", job_block(self.text, "verify-source"))
        self.assertEqual(self.text.count("packages: write"), 1, "only the build job may write packages")
        build = job_block(self.text, "build")
        self.assertIn("packages: write", build)

    def test_image_is_built_from_the_sha_and_its_digest_is_deployed(self):
        build = job_block(self.text, "build")
        self.assertIn('--build-arg BUILD_COMMIT_SHA="${GITHUB_SHA}"', build)
        self.assertIn("digest=${digest}", build)
        deploy = job_block(self.text, "deploy")
        self.assertIn("needs.build.outputs.tag }} ${{ needs.build.outputs.digest", deploy)
        self.assertIn("environment: vps-production", deploy)

    def test_deploy_never_uses_latest(self):
        self.assertNotRegex(job_block(self.text, "deploy"), r"latest")


class RollbackWorkflowTests(unittest.TestCase):
    def test_vps_rollback_is_master_only_confirmed_and_protected(self):
        text = read("vps-rollback.yml")
        self.assertIn("refs/heads/master", text)
        self.assertIn("confirm_database_compatible", text)
        self.assertIn("environment: vps-production", text)
        self.assertNotIn("RENDER_", text)  # no Render secret or variable is read by the VPS rollback

    def test_legacy_render_rollback_cannot_run_on_a_vps_production(self):
        text = read("rollback-production.yml")
        self.assertIn("PRODUCTION_DEPLOY_TARGET != 'render'", text)
        refuse = text.index("Refuse to run unless production is on Render")
        self.assertLess(refuse, text.index("scripts/deployment/rollback-application.sh"))


class ProductionGateTests(unittest.TestCase):
    text = read("production-gate.yml")

    def test_render_checks_only_run_when_production_is_on_render(self):
        block = job_block(self.text, "production-deployment-gate")
        step = block[block.index("Require a previous known-good Render deploy"):]
        self.assertIn("vars.PRODUCTION_DEPLOY_TARGET == 'render'", step[:200])
        self.assertIn("PRODUCTION_DEPLOY_TARGET != 'render'", block)


class BackupWorkflowTests(unittest.TestCase):
    def test_backup_timeout_is_bounded_by_the_rpo_slack(self):
        text = read("database-backup.yml")
        minutes = int(re.search(r"timeout-minutes:\s*(\d+)", text).group(1))
        self.assertLessEqual(minutes, 60)
        self.assertIn("Heartbeat failure", text)
        self.assertIn("Alert on failure", text)


if __name__ == "__main__":
    unittest.main()
