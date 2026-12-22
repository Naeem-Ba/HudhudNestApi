#!/usr/bin/env python3
"""Refuse to build or deploy a production release from anything but a gated commit of master.

Used by .github/workflows/vps-release.yml (job `verify-source`), before any image is built, pushed or deployed.

A run may continue only when ALL of these hold:
  * it was started by hand (workflow_dispatch) - never by a pull request or a push;
  * it runs on refs/heads/master - a feature branch, tag or fork ref can never reach GHCR `latest` or the VPS;
  * the commit is master's tip or one of its ancestors (not a commit that only exists on another branch);
  * the "Production Gate" workflow finished with conclusion `success` on exactly this commit.

Environment (set by the workflow): GITHUB_EVENT_NAME, GITHUB_REF, GITHUB_SHA, GITHUB_REPOSITORY, GH_TOKEN,
optional PRODUCTION_GATE_WORKFLOW (default production-gate.yml).

Optional PRODUCTION_GATE_REPOSITORY (owner/name): read the gate result from that repository instead of the one the
release runs in. Used by the git mirror hudhudnest/HudhudNestApi, which is a fast-forward copy of the source repository
and does not run its own (58 billed minutes) gate: the mirror asks the source repository whether the very same commit
passed there. GH_TOKEN must then be a read-only token for that repository (Actions: read). The commit SHA, master
ancestry and workflow_dispatch checks are unchanged, and are still made in the repository the release runs in.

Exit code 0 = allowed, 1 = refused (every reason is printed as a GitHub error annotation).
"""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys

SHA_RE = re.compile(r"^[0-9a-f]{40}$")
MASTER_REF = "refs/heads/master"
REPOSITORY_RE = re.compile(r"^[A-Za-z0-9-]+/(?!\.{1,2}$)[A-Za-z0-9_.-]+$")


def evaluate(event: str, ref: str, sha: str, is_ancestor_of_master: bool, gate_conclusions: list[str]) -> list[str]:
    """Return the reasons the release must be refused; an empty list means it may proceed."""
    failures: list[str] = []

    if event != "workflow_dispatch":
        failures.append(f"The release must be started by hand (workflow_dispatch), got '{event}'.")

    if ref != MASTER_REF:
        failures.append(f"The release must run on {MASTER_REF}, got '{ref}'. Branches, tags and pull requests cannot publish production images.")

    if not SHA_RE.match(sha or ""):
        failures.append(f"'{sha}' is not a full 40-character commit SHA.")
    elif not is_ancestor_of_master:
        failures.append(f"Commit {sha} is not master's tip or one of its ancestors.")

    if not gate_conclusions:
        failures.append(f"No Production Gate run was found for commit {sha}. Run the Production Gate on master first.")
    elif "success" not in gate_conclusions:
        seen = ", ".join(sorted(set(gate_conclusions)))
        failures.append(f"Production Gate has no successful run for commit {sha} (runs found: {seen}).")

    return failures


def git_is_ancestor(sha: str) -> bool:
    subprocess.run(["git", "fetch", "--no-tags", "origin", "master"], check=True)
    completed = subprocess.run(["git", "merge-base", "--is-ancestor", sha, "FETCH_HEAD"], check=False)
    return completed.returncode == 0


def gate_conclusions_for(repository: str, workflow: str, sha: str) -> list[str]:
    completed = subprocess.run(
        ["gh", "api", f"repos/{repository}/actions/workflows/{workflow}/runs?head_sha={sha}&per_page=50"],
        capture_output=True, text=True, check=False)
    if completed.returncode != 0:
        # An unreadable gate is a refusal, never a pass.
        print(f"::error::Could not read Production Gate runs: {completed.stderr.strip()}")
        return []
    runs = json.loads(completed.stdout).get("workflow_runs", [])
    # head_sha is also what a pull_request run reports; only runs of master count.
    return [str(run.get("conclusion")) for run in runs if run.get("head_branch") == "master"]


def gate_repository(release_repository: str, override: str) -> str | None:
    """Repository whose Production Gate decides; None when the override is not a plain owner/name."""
    override = override.strip()
    if not override:
        return release_repository
    return override if REPOSITORY_RE.match(override) else None


def main() -> int:
    event = os.environ.get("GITHUB_EVENT_NAME", "")
    ref = os.environ.get("GITHUB_REF", "")
    sha = os.environ.get("GITHUB_SHA", "")
    repository = os.environ.get("GITHUB_REPOSITORY", "")
    workflow = os.environ.get("PRODUCTION_GATE_WORKFLOW", "production-gate.yml")
    gate_repo = gate_repository(repository, os.environ.get("PRODUCTION_GATE_REPOSITORY", ""))
    if gate_repo is None:
        # A malformed override is a refusal, never a silent fallback to the release repository.
        print("::error::PRODUCTION_GATE_REPOSITORY must look like owner/name.")
        return 1

    ancestor = git_is_ancestor(sha) if SHA_RE.match(sha) else False
    conclusions = gate_conclusions_for(gate_repo, workflow, sha) if SHA_RE.match(sha) and gate_repo else []

    failures = evaluate(event, ref, sha, ancestor, conclusions)
    for failure in failures:
        print(f"::error::{failure}")
    if failures:
        return 1
    print(f"Release source verified: {sha} is on master and passed the Production Gate.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
