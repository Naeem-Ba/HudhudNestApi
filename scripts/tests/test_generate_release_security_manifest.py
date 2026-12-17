"""Tests for the container-vulnerability waiver policy in generate-release-security-manifest.py.

Run: python3 -m unittest discover -s scripts/tests -p "test_*.py"
"""
import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import unittest
from datetime import date
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "generate-release-security-manifest.py"
SPEC = importlib.util.spec_from_file_location("release_manifest", SCRIPT)
manifest = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(manifest)

TODAY = date(2026, 12, 17)


def waiver(**overrides):
    entry = {
        "id": "CVE-2026-136270",
        "package": "libc6 2.39-0ubuntu8.12",
        "image": "mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra",
        "severity": "HIGH",
        "owner": "Naeem-Ba",
        "expires": "2026-12-24",
        "remediationIssue": "Rebuild on the fixed base image.",
        "rationale": "Base image still ships the vulnerable package.",
    }
    entry.update(overrides)
    return entry


def accept(*entries, today=TODAY):
    failures = []
    accepted = manifest.accepted_container_exception_ids({"container": list(entries)}, today, failures)
    return accepted, failures


def scan(*findings):
    return {"Results": [{"Target": "image (ubuntu 24.04)", "Vulnerabilities": [
        {"VulnerabilityID": i, "PkgName": p, "InstalledVersion": v, "Severity": s} for i, p, v, s in findings
    ]}]}


class WaiverPolicyTests(unittest.TestCase):
    def test_valid_waiver_is_accepted(self):
        accepted, failures = accept(waiver())
        self.assertEqual(failures, [])
        self.assertIn("CVE-2026-136270", accepted)

    def test_waiver_is_valid_on_its_last_day_and_dead_the_next_day(self):
        _, failures = accept(waiver(expires="2026-12-17"))
        self.assertEqual(failures, [])
        accepted, failures = accept(waiver(expires="2026-12-16"))
        self.assertEqual(accepted, {})
        self.assertTrue(any("expired on 2026-12-16" in f for f in failures))

    def test_expired_waiver_blocks_the_finding_again(self):
        accepted, _ = accept(waiver(expires="2026-12-16"))
        counts, blocking = manifest.summarize_trivy_findings(
            scan(("CVE-2026-136270", "libc6", "2.39-0ubuntu8.12", "HIGH")), accepted)
        self.assertEqual(counts["HIGH"], 1)
        self.assertEqual(len(blocking), 1)

    def test_invalid_dates_grant_nothing(self):
        for bad in ("", "2026-13-40", "17/12/2026", "tomorrow", "2026-12-24T00:00:00Z"):
            with self.subTest(expires=bad):
                accepted, failures = accept(waiver(expires=bad))
                self.assertEqual(accepted, {})
                self.assertTrue(any("no valid expiry date" in f for f in failures))

    def test_waiver_longer_than_the_horizon_grants_nothing(self):
        accepted, failures = accept(waiver(expires="2027-06-01"))
        self.assertEqual(accepted, {})
        self.assertTrue(any("more than 30 days" in f for f in failures))

    def test_duplicate_ids_are_rejected(self):
        accepted, failures = accept(waiver(), waiver(package="libc6 2.39-0ubuntu8.12"))
        self.assertTrue(any("listed more than once" in f for f in failures))
        self.assertEqual(len(accepted.get("CVE-2026-136270", [])), 1)

    def test_missing_owner_issue_rationale_or_package_grant_nothing(self):
        for field, expected in (("owner", "no owner"), ("remediationIssue", "no remediationIssue"),
                                ("rationale", "no rationale"), ("package", "no package")):
            with self.subTest(field=field):
                accepted, failures = accept(waiver(**{field: ""}))
                self.assertEqual(accepted, {})
                self.assertTrue(any(expected in f for f in failures))

    def test_wildcards_are_rejected(self):
        for bad in ({"id": "CVE-2026-*"}, {"package": "lib* 1.0"}):
            with self.subTest(entry=bad):
                accepted, failures = accept(waiver(**bad))
                self.assertEqual(accepted, {})
                self.assertTrue(any("wildcard" in f for f in failures))

    def test_policy_flags_in_the_file_cannot_switch_enforcement_off(self):
        failures = []
        accepted = manifest.accepted_container_exception_ids(
            {"container": [waiver(owner="")], "policy": {"exceptionsRequireOwner": False}}, TODAY, failures)
        self.assertEqual(accepted, {})
        self.assertTrue(failures)


class PackageMatchingTests(unittest.TestCase):
    def blocking(self, finding, *entries):
        accepted, _ = accept(*entries)
        return manifest.summarize_trivy_findings(scan(finding), accepted)[1]

    def test_old_image_carrying_the_vulnerable_version_is_waived_only_while_waiver_is_valid(self):
        finding = ("CVE-2026-136270", "libc6", "2.39-0ubuntu8.12", "HIGH")
        self.assertEqual(self.blocking(finding, waiver()), [])
        self.assertEqual(len(self.blocking(finding)), 1)

    def test_new_fixed_image_has_nothing_to_waive(self):
        _, blocking = manifest.summarize_trivy_findings(
            scan(("CVE-2026-121757", "libc6", "2.39-0ubuntu8.13", "MEDIUM")), {})
        self.assertEqual(blocking, [])

    def test_waiver_does_not_cover_the_same_cve_on_another_package(self):
        finding = ("CVE-2026-136270", "libssl3t64", "3.0.13", "HIGH")
        self.assertEqual(len(self.blocking(finding, waiver())), 1)

    def test_waiver_does_not_cover_a_different_version_of_the_package(self):
        finding = ("CVE-2026-136270", "libc6", "2.39-0ubuntu8.11", "HIGH")
        self.assertEqual(len(self.blocking(finding, waiver())), 1)

    def test_waiver_without_version_covers_every_version_of_that_package_only(self):
        entry = waiver(package="libc6")
        self.assertEqual(self.blocking(("CVE-2026-136270", "libc6", "9.9", "HIGH"), entry), [])
        self.assertEqual(len(self.blocking(("CVE-2026-136270", "zlib", "9.9", "HIGH"), entry)), 1)

    def test_other_high_findings_are_never_hidden(self):
        accepted, _ = accept(waiver())
        _, blocking = manifest.summarize_trivy_findings(scan(
            ("CVE-2026-136270", "libc6", "2.39-0ubuntu8.12", "HIGH"),
            ("CVE-2026-999999", "libc6", "2.39-0ubuntu8.12", "CRITICAL")), accepted)
        self.assertEqual([b["id"] for b in blocking], ["CVE-2026-999999"])


class RepositoryFileTests(unittest.TestCase):
    def test_committed_exceptions_file_is_valid_today(self):
        root = Path(__file__).resolve().parents[2]
        data = json.loads((root / "ci" / "vulnerability-exceptions.json").read_text(encoding="utf-8"))
        failures = []
        manifest.accepted_container_exception_ids(data, date.today(), failures)
        self.assertEqual(failures, [], "ci/vulnerability-exceptions.json has an expired or invalid waiver")


class ManifestEndToEndTests(unittest.TestCase):
    def run_manifest(self, trivy_findings, exceptions):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "artifacts/supply-chain").mkdir(parents=True)
            (root / "artifacts/coverage").mkdir(parents=True)
            (root / "ci").mkdir()
            ok = {"status": "passed"}
            files = {
                "artifacts/supply-chain/package-governance-report.json": ok,
                "artifacts/supply-chain/action-pinning-report.json": ok,
                "artifacts/coverage/coverage-threshold-summary.json": {**ok, "lineCoveragePercent": 80, "branchCoveragePercent": 70},
                "artifacts/supply-chain/container-scan.json": scan(*trivy_findings),
                "artifacts/supply-chain/hudhudnest-dotnet.cdx.json": {"components": [{"name": "a"}]},
                "artifacts/supply-chain/hudhudnest-container.spdx.json": {"packages": [{"name": "b"}]},
                "ci/vulnerability-exceptions.json": {"schemaVersion": 1, "container": exceptions, "nuget": []},
            }
            for name, content in files.items():
                (root / name).write_text(json.dumps(content), encoding="utf-8")
            env = dict(os.environ, GITHUB_SHA="a" * 40, HUDHUDNEST_IMAGE_REF="img", HUDHUDNEST_IMAGE_DIGEST="sha256:" + "b" * 64)
            completed = subprocess.run([sys.executable, str(SCRIPT), "--repository-root", str(root)],
                                       env=env, capture_output=True, text=True, check=False)
            result = json.loads((root / "artifacts/supply-chain/release-security-manifest.json").read_text(encoding="utf-8"))
            return completed.returncode, result

    def test_old_image_without_a_waiver_fails_the_manifest(self):
        code, result = self.run_manifest([("CVE-2026-136270", "libc6", "2.39-0ubuntu8.12", "HIGH")], [])
        self.assertEqual(code, 1)
        self.assertEqual(result["result"], "failed")

    def test_old_image_with_expired_waiver_fails_twice(self):
        code, result = self.run_manifest([("CVE-2026-136270", "libc6", "2.39-0ubuntu8.12", "HIGH")],
                                         [waiver(expires="2026-12-16")])
        self.assertEqual(code, 1)
        self.assertEqual(len(result["failures"]), 2)

    def test_fixed_image_passes_without_any_waiver(self):
        code, result = self.run_manifest([("CVE-2026-121757", "libc6", "2.39-0ubuntu8.13", "MEDIUM")], [])
        self.assertEqual(code, 0)
        self.assertEqual(result["result"], "passed")


if __name__ == "__main__":
    unittest.main()
