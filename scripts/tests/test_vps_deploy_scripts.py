"""Tests for deploy/scripts (ci-deploy.sh, verify-image.sh, deploy.sh, rollback.sh) with a fake docker.

Nothing here touches Docker, a registry, a VPS or the network.
Run: python3 -m unittest discover -s scripts/tests -p "test_*.py"
"""
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[2] / "deploy" / "scripts"
SHA_A = "a" * 40
SHA_B = "b" * 40
SHA_C = "c" * 40
DIGEST_OK = "sha256:" + "1" * 64
DIGEST_OTHER = "sha256:" + "2" * 64

FAKE_DOCKER = r'''#!/usr/bin/env bash
# Fake docker: behaviour comes from env FAKE_REVISION / FAKE_DIGEST / FAKE_HEALTH; every call is logged.
echo "docker $*" >> "${FAKE_LOG}"
if [ "$1" = "image" ] && [ "$2" = "inspect" ]; then
  fmt="$4"
  case "${fmt}" in
    *Labels*) printf '%s\n' "${FAKE_REVISION}" ;;
    *RepoDigests*) printf 'ghcr.io/o/hudhudnestapi@%s\n' "${FAKE_DIGEST}" ;;
  esac
  exit 0
fi
if [ "$1" = "compose" ] && [ "$2" = "exec" ]; then exit "${FAKE_HEALTH:-0}"; fi
exit 0
'''


class Sandbox:
    def __init__(self, tag_state="", deployed_log="", api_image="ghcr.io/o/hudhudnestapi:" + SHA_A):
        self.root = Path(tempfile.mkdtemp())
        (self.root / "scripts").mkdir()
        for name in ("ci-deploy.sh", "verify-image.sh", "deploy.sh", "rollback.sh"):
            shutil.copy(SCRIPTS / name, self.root / "scripts" / name)
            (self.root / "scripts" / name).chmod(0o755)
        (self.root / "bin").mkdir()
        docker = self.root / "bin" / "docker"
        docker.write_text(FAKE_DOCKER)
        docker.chmod(0o755)
        sleeper = self.root / "bin" / "sleep"      # deploy.sh waits up to 150 s for /health/ready
        sleeper.write_text("#!/usr/bin/env bash\nexit 0\n")
        sleeper.chmod(0o755)
        (self.root / ".env").write_text(f"API_IMAGE={api_image}\n")
        (self.root / ".deployed-tags").write_text(tag_state)
        (self.root / ".deployed-log").write_text(deployed_log)
        self.log = self.root / "docker.log"
        self.log.write_text("")

    def stub_deploy(self):
        stub = self.root / "scripts" / "deploy.sh"
        stub.write_text('#!/usr/bin/env bash\necho "DEPLOY $*"\n')
        stub.chmod(0o755)

    def run(self, script, *args, env=None):
        full = dict(os.environ, PATH=f"{self.root / 'bin'}:{os.environ['PATH']}", FAKE_LOG=str(self.log),
                    FAKE_REVISION=SHA_B, FAKE_DIGEST=DIGEST_OK)
        full.update(env or {})
        full.pop("SSH_ORIGINAL_COMMAND", None) if "SSH_ORIGINAL_COMMAND" not in (env or {}) else None
        return subprocess.run(["bash", str(self.root / "scripts" / script), *args], cwd=self.root, env=full,
                              capture_output=True, text=True, check=False)

    def read(self, name):
        return (self.root / name).read_text()

    def cleanup(self):
        shutil.rmtree(self.root, ignore_errors=True)


class SandboxCase(unittest.TestCase):
    def sandbox(self, **kwargs):
        box = Sandbox(**kwargs)
        self.addCleanup(box.cleanup)
        return box


class CiDeployForcedCommandTests(SandboxCase):
    def run_cmd(self, command):
        box = self.sandbox()
        box.stub_deploy()
        stub = box.root / "scripts" / "rollback.sh"
        stub.write_text('#!/usr/bin/env bash\necho "ROLLBACK $*"\n')
        stub.chmod(0o755)
        return box.run("ci-deploy.sh", env={"SSH_ORIGINAL_COMMAND": command})

    def test_accepts_a_sha_digest_and_rollback_forms(self):
        cases = {
            SHA_A: f"DEPLOY {SHA_A}",
            f"{SHA_A} {DIGEST_OK}": f"DEPLOY {SHA_A} {DIGEST_OK}",
            "rollback": "ROLLBACK",
            f"rollback {SHA_B}": f"ROLLBACK {SHA_B}",
        }
        for command, expected in cases.items():
            with self.subTest(command=command):
                result = self.run_cmd(command)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(result.stdout.strip(), expected)

    def test_refuses_everything_else(self):
        bad = ["", "latest", "main", SHA_A[:39], SHA_A + "0", SHA_A.upper(), f"{SHA_A} sha256:short",
               f"{SHA_A} {DIGEST_OK} extra", f"{SHA_A}; rm -rf /", f"{SHA_A}\nrollback", "rollback latest",
               f"rollback {SHA_A} {SHA_B}", "bash -c id", f"$(id) {DIGEST_OK}", "ROLLBACK"]
        for command in bad:
            with self.subTest(command=command):
                result = self.run_cmd(command)
                self.assertEqual(result.returncode, 2, result.stdout)
                self.assertIn("refused", result.stderr)
                self.assertNotIn("DEPLOY", result.stdout)
                self.assertNotIn("ROLLBACK", result.stdout)


class VerifyImageTests(SandboxCase):
    def verify(self, *args, **env):
        return self.sandbox().run("verify-image.sh", f"ghcr.io/o/hudhudnestapi:{SHA_B}", *args, env=env)

    def test_matching_revision_and_digest_pass_and_print_the_digest(self):
        result = self.verify(SHA_B, DIGEST_OK)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), DIGEST_OK)

    def test_revision_label_for_another_commit_is_refused(self):
        result = self.verify(SHA_C, DIGEST_OK)
        self.assertEqual(result.returncode, 1)
        self.assertIn("MISMATCH", result.stderr)

    def test_missing_revision_label_is_refused(self):
        result = self.verify(SHA_B, DIGEST_OK, FAKE_REVISION="")
        self.assertEqual(result.returncode, 1)

    def test_digest_that_is_not_the_pushed_one_is_refused(self):
        result = self.verify(SHA_B, DIGEST_OTHER)
        self.assertEqual(result.returncode, 1)
        self.assertIn("expected " + DIGEST_OTHER, result.stderr)

    def test_without_an_expected_digest_only_the_label_is_checked(self):
        result = self.verify(SHA_B)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.strip(), DIGEST_OK)

    def test_bad_arguments_are_refused(self):
        self.assertEqual(self.verify("latest").returncode, 2)
        self.assertEqual(self.verify(SHA_B, "sha256:nope").returncode, 2)


class DeployScriptTests(SandboxCase):
    def test_a_non_sha_tag_such_as_latest_is_refused_before_anything_runs(self):
        box = self.sandbox()
        result = box.run("deploy.sh", "latest")
        self.assertEqual(result.returncode, 2)
        self.assertEqual(box.read("docker.log"), "")

    def test_verification_failure_aborts_and_leaves_the_running_version_alone(self):
        box = self.sandbox()
        before = box.read(".env")
        result = box.run("deploy.sh", SHA_B, DIGEST_OTHER)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(box.read(".env"), before)
        self.assertNotIn("compose up", box.read("docker.log"))
        self.assertEqual(box.read(".deployed-tags"), "")

    def test_wrong_revision_label_aborts(self):
        box = self.sandbox()
        result = box.run("deploy.sh", SHA_B, env={"FAKE_REVISION": SHA_C})
        self.assertEqual(result.returncode, 1)
        self.assertNotIn("compose up", box.read("docker.log"))

    def test_verified_image_is_deployed_and_its_digest_recorded(self):
        box = self.sandbox()
        result = box.run("deploy.sh", SHA_B, DIGEST_OK)
        self.assertEqual(result.returncode, 0, result.stderr)
        env_file = box.read(".env")
        self.assertIn(f"API_IMAGE=ghcr.io/o/hudhudnestapi:{SHA_B}", env_file)
        self.assertIn(f"API_IMAGE_DIGEST={DIGEST_OK}", env_file)
        self.assertEqual(box.read(".deployed-tags").split(), [SHA_B])
        self.assertIn(f"{SHA_B} {DIGEST_OK}", box.read(".deployed-log"))

    def test_unhealthy_new_version_restores_the_previous_image_and_digest(self):
        box = self.sandbox()
        (box.root / ".env").write_text(f"API_IMAGE=ghcr.io/o/hudhudnestapi:{SHA_A}\nAPI_IMAGE_DIGEST={DIGEST_OTHER}\n")
        result = box.run("deploy.sh", SHA_B, DIGEST_OK, env={"FAKE_HEALTH": "1"})
        self.assertEqual(result.returncode, 1)
        env_file = box.read(".env")
        self.assertIn(f"API_IMAGE=ghcr.io/o/hudhudnestapi:{SHA_A}", env_file)
        self.assertIn(f"API_IMAGE_DIGEST={DIGEST_OTHER}", env_file)
        self.assertEqual(box.read(".deployed-tags"), "")


class RollbackScriptTests(SandboxCase):
    def rollback(self, *args, tags=(SHA_A, SHA_B), log=""):
        box = self.sandbox(tag_state="".join(t + "\n" for t in tags), deployed_log=log)
        box.stub_deploy()
        return box.run("rollback.sh", *args)

    def test_default_target_is_the_previous_tag_with_its_recorded_digest(self):
        result = self.rollback(log=f"2026-12-16T10:00:00Z {SHA_A} {DIGEST_OK}\n2026-12-17T10:00:00Z {SHA_B} {DIGEST_OTHER}\n")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip().splitlines()[-1], f"DEPLOY {SHA_A} {DIGEST_OK}")

    def test_a_tag_deployed_before_digests_were_logged_still_rolls_back_with_a_warning(self):
        result = self.rollback()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip().splitlines()[-1], f"DEPLOY {SHA_A}")
        self.assertIn("WARNING", result.stderr)

    def test_a_named_tag_must_have_been_deployed_healthy_here(self):
        result = self.rollback(SHA_C)
        self.assertEqual(result.returncode, 1)
        self.assertIn("never deployed healthy", result.stderr)
        self.assertNotIn("DEPLOY", result.stdout)

    def test_the_running_tag_is_not_a_rollback_target(self):
        result = self.rollback(SHA_B)
        self.assertEqual(result.returncode, 1)
        self.assertIn("already the running tag", result.stderr)

    def test_non_sha_arguments_are_refused(self):
        for bad in ("latest", "main", SHA_A[:10]):
            with self.subTest(bad=bad):
                self.assertEqual(self.rollback(bad).returncode, 2)

    def test_nothing_to_roll_back_to(self):
        self.assertEqual(self.rollback(tags=(SHA_A,)).returncode, 1)
        self.assertEqual(self.rollback(tags=()).returncode, 1)

    def test_redeployed_tag_in_history_does_not_make_rollback_a_noop(self):
        result = self.rollback(tags=(SHA_A, SHA_B, SHA_B))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip().splitlines()[-1], f"DEPLOY {SHA_A}")


if __name__ == "__main__":
    unittest.main()
