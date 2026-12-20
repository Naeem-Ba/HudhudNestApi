import importlib.util
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "deployment" / "verify_release_source.py"
SPEC = importlib.util.spec_from_file_location("verify_release_source", SCRIPT)
policy = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(policy)

SHA = "a" * 40


def evaluate(**overrides):
    args = dict(event="workflow_dispatch", ref="refs/heads/master", sha=SHA, is_ancestor_of_master=True,
                gate_conclusions=["success"])
    args.update(overrides)
    return policy.evaluate(**args)


class ReleaseSourcePolicyTests(unittest.TestCase):
    def test_gated_master_commit_is_allowed(self):
        self.assertEqual(evaluate(), [])

    def test_gate_with_an_earlier_failed_rerun_still_counts_when_one_run_succeeded(self):
        self.assertEqual(evaluate(gate_conclusions=["failure", "success", "cancelled"]), [])

    def test_feature_branch_is_refused(self):
        failures = evaluate(ref="refs/heads/claude/feature")
        self.assertTrue(any("refs/heads/master" in f for f in failures))

    def test_tag_and_pull_request_refs_are_refused(self):
        for ref in ("refs/tags/v1.0.0", "refs/pull/12/merge", "refs/heads/master-copy", "master", ""):
            with self.subTest(ref=ref):
                self.assertTrue(evaluate(ref=ref))

    def test_push_and_pull_request_events_are_refused(self):
        for event in ("push", "pull_request", "schedule", "workflow_run"):
            with self.subTest(event=event):
                self.assertTrue(evaluate(event=event))

    def test_commit_that_is_not_on_master_is_refused(self):
        failures = evaluate(is_ancestor_of_master=False)
        self.assertTrue(any("not master's tip" in f for f in failures))

    def test_commit_without_any_gate_run_is_refused(self):
        failures = evaluate(gate_conclusions=[])
        self.assertTrue(any("No Production Gate run" in f for f in failures))

    def test_commit_whose_gate_did_not_succeed_is_refused(self):
        for conclusions in (["failure"], ["cancelled"], ["None"], ["skipped", "timed_out"]):
            with self.subTest(conclusions=conclusions):
                failures = evaluate(gate_conclusions=conclusions)
                self.assertTrue(any("no successful run" in f for f in failures))

    def test_malformed_sha_is_refused(self):
        for sha in ("", "main", "abc123", "A" * 40, "g" * 40, SHA + "0"):
            with self.subTest(sha=sha):
                self.assertTrue(evaluate(sha=sha))

    def test_every_violation_is_reported_at_once(self):
        failures = evaluate(event="push", ref="refs/heads/x", is_ancestor_of_master=False, gate_conclusions=[])
        self.assertGreaterEqual(len(failures), 4)


class GateRepositoryTests(unittest.TestCase):
    def test_default_is_the_repository_the_release_runs_in(self):
        for override in ("", "   "):
            with self.subTest(override=override):
                self.assertEqual(policy.gate_repository("hudhudnest/HudhudNestApi", override), "hudhudnest/HudhudNestApi")

    def test_override_selects_the_source_repository(self):
        self.assertEqual(policy.gate_repository("hudhudnest/HudhudNestApi", " Naeem-Ba/HudhudNestApi "),
                         "Naeem-Ba/HudhudNestApi")

    def test_malformed_override_is_refused_not_ignored(self):
        for override in ("Naeem-Ba", "a/b/c", "../x", "a/b?x=1", "a b/c", "a/b;rm", "/b", "a/", "a/..", "a/."):
            with self.subTest(override=override):
                self.assertIsNone(policy.gate_repository("hudhudnest/HudhudNestApi", override))


if __name__ == "__main__":
    unittest.main()
