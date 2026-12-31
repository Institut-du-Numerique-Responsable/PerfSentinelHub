# Contributing to PerfSentinelHub

Thank you for contributing. Keep changes focused, preserve the AGPL-3.0-only license, and avoid adding dependencies or abstractions unless the existing platform cannot meet the requirement.

> **Two-factor authentication (2FA) required.** The INR requires it from all members and collaborators of its repositories, and recommends it to everyone who contributes. Turn it on for your GitHub account: [instructions](https://docs.github.com/en/authentication/securing-your-account-with-two-factor-authentication-2fa/configuring-two-factor-authentication).

## Before you start

Use .NET SDK 10.0.405, Python 3, Docker, Helm 4, and the security tools used by the relevant Make targets. Package restores are locked. Do not edit generated `bin`, `obj`, coverage, or release output.

For a defect or behavior change, write a test that demonstrates the failure before changing production code. Run the narrow test during development, then run:

```bash
make verify-fast
```

Before requesting review, run the broader gate when your platform has its required native and container tools:

```bash
make verify
make security
```

`make verify-fast` restores locked tools and packages, checks formatting, runs Python and .NET tests, enforces coverage, and validates analysis and secret metadata. `make verify` adds NativeAOT, dependency audit, image scanning, and Helm validation. `make security` checks dependency vulnerabilities, temporary security exceptions, analysis configuration, and supply-chain declarations. Explain any platform-specific command you could not run; do not claim it passed.

`make release-check VERSION=0.29.6` validates repository version consistency before a
signed tag is created.

The protected GitHub check is `CI / Gate`, from the dedicated PerfSentinel CI Gate App. A
GitHub Actions check of the same name does not satisfy that App-backed boundary.

The toolchain is pinned: .NET SDK 10.0.405, ASP.NET and SQLite 10.0.16, SQLitePCLRaw
3.0.5, Helm 4.2.3, and SHA-pinned GitHub Actions (checkout 7.0.1, setup-dotnet 6.0.0,
setup-helm 5.1.0, Trivy Action 0.36.0). Runtime containers are non-root, read-only, and
based on digest-pinned official NativeAOT and chiseled images.

## Commit and pull request rules

Create a topic branch, keep commits reviewable, and sign every commit. Configure an SSH or GPG signing key supported by GitHub, then verify locally before pushing:

```bash
git config commit.gpgsign true
git log --show-signature -1
```

Open a pull request against `main`, complete the pull request checklist, and resolve every review conversation. A pull request lands as a merge commit, the only merge method enabled: it keeps every signed commit of the branch as pushed, where rebase merging rewrites them unsigned and squash merging replaces them. Bring a branch that is behind `main` up to date with a merge commit or a local signed rebase, never with GitHub's rebase update, which drops the signatures. The repository disallows direct pushes, force pushes, and branch deletion, and only repository administrators can bypass these rules. The solo-maintainer policy requires zero additional approving reviews, but it still requires a pull request, signed commits, resolved conversations, and every required check.

Required checks include the dedicated-App-authored `CI / Gate`, SonarCloud, CodeQL, and dependency review. A check named `CI / Gate` from GitHub Actions or any other source does not satisfy the dedicated App boundary.

## Use of AI

Did you use an AI tool to prepare an issue, a pull request or an analysis (audit, report, scan result)? State in the description:

- the tool and the model, with its version, for example "Claude Code, Claude Opus 5.6" or "Ollama, qwen3-coder 30B";
- its role: research, writing, code, translation or analysis;
- what you reviewed or tested yourself.

If you used no AI, write "none". You remain responsible for the content you submit. Name the tool in the description, and do not list it as an author or co-author of the commits.

## Fork trust boundary

Fork pull requests run secret-free validation. Fork code never receives repository secrets and cannot publish the required `CI / Gate` check. After inspecting the current head commit, a maintainer may run the trusted workflow with the exact pull request number and full head SHA. A changed head requires a new inspection and dispatch. Never add a secret to a fork workflow, use `pull_request_target` to execute fork code, or weaken a check to make an untrusted run pass.

## Security reports

Do not report vulnerabilities in a public issue or pull request. Follow `SECURITY.md` and use GitHub private vulnerability reporting. Remove credentials, private findings, and sensitive logs from ordinary bug reports.

## Documentation assets

Two chains, both run by hand. Neither is required to merge, and CI only checks
the values the diagrams draw against the code.

**Diagrams.** The ten figures under `docs/diagrams/svg/` are drawn by the Python
build in `docs/diagrams/src/build/`, one module per figure, never edited by hand. A
change to a figure, or to the C# value it draws, means changing its module and
running `python3 docs/diagrams/src/build/build.py` with `DIAGRAM_DESIGN_SKILL` set
(see that folder's README), then committing the HTML sources and the four SVGs it
rewrites: light and dark, English and French. A second build must rewrite the same
bytes. `python3 docs/diagrams/src/build/build.py --check-constants` needs no skill,
and the `Diagram constants` workflow runs it on pull requests.

**Screenshots.** `tests/browser` captures the launcher screens into
`docs/img/hub/`. See its README: it needs a perf-sentinel binary, and `ffmpeg`
for the GIFs.

## French text

Where the French text lives. Each French file follows its English source in the same
commit:

- `README-FR.md`, `docs/FR/*-FR.md` and `tests/browser/README-FR.md`, mirrors of their English pages;
- `examples/FR/`, the French dashboards;
- the French strings of `PerfSentinelHub/Localization/HubText.cs`, `PerfSentinelHub/Recaps/RecapText.cs`
  and `PerfSentinelHub/wwwroot/text-fr.js`, and the tests that assert them;
- the `FR` label tables and French notes of `docs/diagrams/src/build/d_*.py`, and what the build
  makes of them: `docs/diagrams/src/<name>_fr.html`, `docs/diagrams/svg/<name>_fr.svg` and
  `<name>_fr_dark.svg`.

## Documentation and licensing

Update operator documentation when commands, configuration, trust boundaries, or supported artifacts change. Contributions are accepted under the repository's AGPL-3.0-only license; by submitting a contribution, you confirm that you have the right to provide it under that license.
