# Dependency update policy

Dependabot is the only dependency update service for this repository. It owns NuGet packages,
Docker images, Helm chart dependencies, and GitHub Actions. Renovate and dependency auto-merge are
not allowed.

## Ordinary version updates

Dependabot checks every ecosystem on Monday at 06:00 in `Europe/Paris`. Each ecosystem has a limit
of five open version-update pull requests. Pull requests receive the `dependencies` label and an
`ecosystem:<name>` label.

Ordinary minor and patch updates are grouped only within their own ecosystem. Major updates remain
individual so that compatibility changes receive a separate review. Security updates are never
included in an ordinary group.

GitHub Actions have a second group, `inventory-sync-actions`, for the actions that
`dependabot-inventory.yml` itself uses: `step-security/harden-runner`, `actions/checkout` and
`actions/create-github-app-token`. Their bumps need the manual sync described below, so they stay
apart from the other actions, whose sync is automatic. The group comes first because Dependabot
uses the first group that matches, and the dependency-automation check requires that order. A test
fails when the group no longer lists exactly the actions of that workflow.

The Hub runs on .NET LTS releases only. Dependabot ignores major updates of the packages and images
tied to the runtime (`Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.Data.Sqlite`, `dotnet/sdk`,
`dotnet/runtime-deps`), so it never proposes an STS release. Moving to the next LTS is a dedicated
pull request that changes the target framework, `global.json`, the base images, these packages and
every lock file together. `ignore` is the only optional Dependabot option, and the
dependency-automation check accepts it only for major updates.

Only stable releases are eligible. Stable repository declarations and `allowPrerelease: false` in
`global.json` form the baseline, and the dependency-automation and supply-chain checks reject a
prerelease opt-in or prerelease inventory entry.

Stable releases are adopted immediately. No Dependabot entry sets `cooldown`, and the
dependency-automation check rejects one: the protection is human review, pinned lockfiles and
checksums, and the full pipeline running before any merge, not a waiting period. Manually pinned
inventory entries follow the same rule and may adopt a stable release as soon as it ships.

## Inventory sync

Dependabot moves the pins in the workflows, the Dockerfile, the NuGet declarations and lock files,
and `.config/dotnet-tools.json`, but not their entries in `config/supply-chain.json`. On each
Dependabot pull request, `.github/workflows/dependabot-inventory.yml` runs
`scripts/sync-supply-chain.py` from the base branch. The script refills every moved entry from the
official source the online supply-chain check reads, refuses a tag or digest that does not resolve
to the declared pin, and runs the offline check on the result. A dedicated GitHub App, whose
credentials are Dependabot secrets, commits the refilled inventory on the pull request branch. Its
commit is signed and starts the CI again. The SDK-injected NativeAOT packages follow the .NET SDK
and stay manual. Run the script from the repository root to refill the inventory locally.

A run uses the pull request's own copy of the workflow, so a bump of one of the sync's own actions
would hand the App private key to action code nobody has read yet. A first job, which runs no
action, compares `dependabot-inventory.yml` with the base branch, and the job holding the key only
runs when they match. When they differ, the run leaves an "Inventory sync skipped" notice and mints
no token: review the new action versions, run `python3 scripts/sync-supply-chain.py`, and commit
`config/supply-chain.json` by hand on the pull request branch.

The CI run on the same pull request has no such guard. When a bump moves an action that `ci.yml`
uses, the run started by the App commit, or by your own inventory commit, hands `SONAR_TOKEN` and
the CI gate App private key to that new action code before review. That key can publish the
required `CI / Gate` check on any commit, so read the action diff of such a bump before merging it
even when the gate is green, and rotate both credentials if a bumped action is later reported
compromised. A guard there would need a job outside the harden-runner-first rule and a new entry in
the gate's result matrix, so it is not in place yet.

## Security updates and exceptions

Security updates are not delayed either and remain in individual pull requests. They do not bypass
review, locked restore, dependency review, static analysis, vulnerability scanning, or the
aggregate CI gate. There is no auto-merge path.

A security fix is pinned in `config/supply-chain.json` like any other entry, with its advisory and
reason recorded. Prereleases, broad ranges, and standing exceptions are not permitted.

## Licences

The OSV scan enforces an allowlist of `MIT`, `Apache-2.0` and `blessing`. A package whose licence
falls outside it is a build failure, and `osv-scanner.toml` is the only place an exception may be
recorded, one package and one version at a time, never as a range.

Two entries exist today. SQLite declares the SPDX-listed SQLite Blessing, which the scanner does
not infer on its own, so its licence is restated rather than waived.
`Microsoft.Testing.Extensions.CodeCoverage` is the single genuine exception: it ships under
MICROSOFT SOFTWARE LICENSE TERMS because it carries a proprietary native coverage engine. It is
accepted only because it is a test-only, build-time dependency that the published Hub binary never
links or redistributes, so it does not reach anyone receiving the Hub under AGPL-3.0. It is
Microsoft's own collector for Microsoft.Testing.Platform, which xunit.v3 4 requires since the .NET
10 SDK dropped the VSTest bridge, and coverlet has no working equivalent there yet. The exception
is pinned to one version, so a bump forces the reasoning to be made again, and it should be dropped
as soon as an SPDX-licensed collector supports the platform.

## Review and activation

Before merging any dependency pull request:

1. Update the supply-chain inventory when the version, digest, commit SHA, release timestamp, or
   official source changes.
2. Run `python3 scripts/check-dependency-automation.py` and the full repository gate.
3. Review major updates separately and verify all lockfiles and immutable pins changed together.
4. Merge manually only after every required check passes.

When the repository becomes public, create the `dependencies` and four `ecosystem:*` labels before
enabling Dependabot version and security updates. GitHub ignores configured labels that do not yet
exist, so label creation is part of activation rather than a claim made by this private repository.

The configuration follows GitHub's current Dependabot options reference:

- <https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-options-reference>
- <https://docs.github.com/en/code-security/tutorials/secure-your-dependencies/optimizing-pr-creation-version-updates>
- <https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/manage-your-dependency-security/customizing-dependabot-security-prs>
