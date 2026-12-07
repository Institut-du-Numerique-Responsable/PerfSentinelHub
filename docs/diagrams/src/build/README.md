# Documentation diagrams: build

`build.py` draws the Hub's ten figures in light and dark, in English and in French: `hub-integration`, `push-and-poll`, `analysis-run`, `retention-clocks`, `run-states`, `recap-flow`, `action-confirmation`, `share-card`, `access-decision` and `deployment-shapes`. It writes:

- the working sources to `docs/diagrams/src/<name>.html` and `<name>_fr.html`;
- the four SVGs of each figure to `docs/diagrams/svg/<name>.svg`, `<name>_dark.svg`, `<name>_fr.svg` and `<name>_fr_dark.svg`.

```bash
DIAGRAM_DESIGN_SKILL=/path/to/diagram-design/skills/diagram-design \
  python3 docs/diagrams/src/build/build.py                 # all ten
  python3 docs/diagrams/src/build/build.py run-states      # one
```

The build is an adapted copy of perf-sentinel's `docs/diagrams/src/build/`, so the Hub's figures share the engine's palette, type ramp and code chips. It depends on nothing in the engine repository.

Dependencies:

- Python 3.10 or later, standard library only.
- The `diagram-design` skill, pinned at version 2.6.193, from [github.com/cathrynlavery/diagram-design](https://github.com/cathrynlavery/diagram-design). Installed as a Claude Code plugin, it sits under `~/.claude/plugins/cache/diagram-design/diagram-design/2.6.193/skills/diagram-design`. The build runs its `scripts/`: `self_check.py` and `verify_geometry.py` check each figure, and `export_svg.py --system-fonts` exports it. `DIAGRAM_DESIGN_SKILL` points at the directory holding `scripts/`. Another version can change the checks or the export bytes.
- The fonts come from `PerfSentinelHub/wwwroot/fonts.css`, the OFL subsets the launcher already embeds (the same file as the engine's report). The build injects DM Sans 400 and 600 and JetBrains Mono 400 and 500 into each SVG, so GitHub renders them through an `<img>` without fetching anything. The subsets lack `→`, `≥`, `≤`, `√` and `Σ`: a label with one of them would fall back to a system face, so the figures spell those out.

Each figure lives in one module: `d_integration.py`, `d_push_poll.py`, `d_analysis_run.py`, `d_retention.py`, `d_run_states.py`, `d_recap_flow.py`, `d_action_confirmation.py`, `d_share_card.py`, `d_access.py`, `d_deployment.py`. `lib.py` holds the palette (the dashboard tokens of `PerfSentinelHub/wwwroot/tokens.css`), the type ramp and the node and connector helpers. Each module names the C# code it follows in its docstring: a change there means checking the module.

Every figure draws constants of the Hub. Each module lists them in `CS_INPUTS`, by C# file, as `Type.NAME` with the value it draws. `build.py` reads them from the C# sources and fails when one differs or is gone. It reads four forms: a `const` of a numeric type (`const int MaxImports = 4;`, products and shifts of literals included) or of `string`, a `static readonly TimeSpan` (`TimeSpan.FromMinutes(1)`, in seconds), a `static readonly Version` (`new(0, 51, 0)`, as the text `0.51.0`), and a property default (`public TimeSpan Retention { get; set; } = TimeSpan.FromDays(180);`, in seconds too). `Type.*` is the sorted list of a type's string constants, so a figure that lists every failure code or run status notices a new one. Change the module's value, then rebuild.

`python3 docs/diagrams/src/build/build.py --check-constants` runs that check alone, for every figure, on the standard library: it needs no skill and writes nothing. The `Diagram constants` workflow (`.github/workflows/diagram-constants.yml`) runs it on every pull request and push to `main` that touches `docs/diagrams/src/build/` or a C# file under `PerfSentinelHub/`, since `ci.yml` runs no such check and does not run on `main`.

Code is marked in the labels with backticks: configuration keys, routes, table and column names, identifiers and run statuses render as code chips, in JetBrains Mono on the dashboard's inline-code fill. A chip sits right after the text before it, placed from the advance widths of `metrics.json`, and wraps the ink extent of the mono face (tallest and deepest printable ASCII glyph, also in `metrics.json`) with the same margin above and below, so no slash, bracket or asterisk touches its border. The chips of one line share a baseline, centred on their own ink, so an x-height-only identifier does not sit low. Two lines that both carry chips are pushed apart until 3 px separate the chips. `measure_fonts.mjs` measures those widths and extents in a browser; run it again, with a Playwright install (`node docs/diagrams/src/build/measure_fonts.mjs tests/browser` after `npm ci` there), when `fonts.css` changes or a label brings a new character: the build fails on a character `metrics.json` does not hold.

The build also fails on a line wider than the room its node, zone or the figure's margin leaves it, from the same measured widths, and on a label or guard of a sequence that sits on a lifeline, whose mask would hide it. The skill's own check budgets an average glyph per character, so a line of narrow letters and chips can pass it and still touch its border.

Both languages share one geometry. Each module maps every English label to its French one in an `FR` table: code spans are never translated, a line break in a translation adds a line to its node, and French numbers take a decimal comma on the way out, outside code (`fr_int` writes their thousands with a space). A label missing from the table fails the build. Free-standing notes come as an English and a French tuple of lines.

The build is deterministic: a second run rewrites the same bytes. It exits non-zero when a skill check, an export, a fit check or a C# constant check fails.

The first five figures were redrawn from the Mermaid sources `docs/diagrams/mmd/` used to hold, against the code rather than copied; the other five were drawn from the code alone. Each module's docstring names the code it follows and, where one applies, a value it draws that `--check-constants` cannot read.
