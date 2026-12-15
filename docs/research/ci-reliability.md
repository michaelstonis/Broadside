# CI reliability (research, 2026-12-03)

Issue #839. The owner asked why pull requests fail CI so often, and to fix it. This report measures one week of pull-request CI,
classifies every failed job, and lists what was fixed, what is proposed and what is left. The "after" section is a projection from
the same week; the issue's acceptance (90% of correct pull requests green on the first run, over the next 20) is measured once the
fixes have merged.

## Summary

1. **Only 36% of pushed commits went green on their first try** (92 of 253 commits whose runs were not canceled, all workflows
   together). For CI alone it was 56%, for the benchmark gate 74%, for Docs 87%. 72% of pull-request branches needed more than one
   CI run, and 21% had a manual rerun.
2. **Most red runs were not bugs.** Of 310 failed jobs (not counting the `ci` roll-up or jobs in runs a newer push canceled):

   | Class | Jobs | Share |
   |---|---:|---:|
   | Process: a baseline, snapshot or doc check the author did not update | 166 | 54% |
   | Real: the change, or the base branch, was broken | 87 | 28% |
   | Flaky test | 35 | 11% |
   | Infrastructure: downloads, emulators, runners | 22 | 7% |

   On top of those, 67 benchmark `gate` jobs were red only because a newer push had canceled their run (fixed in #871).
3. **Top causes**, in failed jobs: allocation-baseline updates for intended changes (56); decision-record numbers in XML docs and pages (24);
   the 67 canceled-run gate jobs; size-probe baselines (20); corpus-wide bench totals and new corpus cases (15 on their own, 39 with
   other findings); `dotnet format` not run (11); the Blazor size budget (10); `WebGLBackendTests` (9); the MAUI app stopped on a
   just-booted emulator (7); the veraPDF corpus snapshot (7); the diagnostics table (7); conformance citations (7).
4. **Queue time is real.** A pushed commit starts 46 jobs (median; 61 at p90) and 370 runner minutes. A full CI run takes 44 minutes
   (median; 92 at p90) while its longest job takes 17: the other 27 minutes are queueing and the dependency chain. 85 of 299 CI runs
   (28%) had a job wait more than 30 minutes to start, and 9 more than an hour. The timing shards of the benchmark gate are 35% of all
   runner minutes, the fuzz smoke shards 13%.
5. **Projected effect** on the same week, for commits with no real failure (the issue's "correct code"): 45% green on the first run
   today, 54% with the technical fixes (#871, #872, #873, #870), 69% when the pre-push checklist is followed, 71% with the veraPDF
   proposal, 93% with the label for CI-recorded figures. **The 90% target needs that decision**: what remains is almost all figures recorded on the CI runner that an author
   cannot produce locally (the allocation baseline, the size probes, the Blazor size budget; 56 of the 60 remaining red commits).

## Method

- **Data.** Every workflow run with event `pull_request` from 2026-11-26 22:27 to 2026-12-03 17:34 UTC: 1,896 runs (310 CI, 299
  benchmark gate, 305 Docs, 400 PR checks, 244 render determinism, 128 Android, 101 MAUI Android, 101 MAUI UI tests, 8 performance
  report) over 131 branches and 312 commits, with every job of every attempt (`actions/runs/{id}/jobs?filter=all`, 16,459 jobs).
  The list API returns 1,000 runs per query, so the second 900 came from a `created<` query.
- **Logs.** The log of each of the 381 failed jobs other than the `ci` roll-up (`actions/jobs/{id}/logs`).
- **Classification.** By the failed step, the `##[error]` annotations and the failed test names (`failed <Test>` in the xUnit
  output), then by hand for what the rules left:
  - *cancellation*: the run was canceled by a newer push and the job failed because of it;
  - *process*: a check whose fix is bookkeeping (a baseline, budget or snapshot, formatting, a doc table, a citation, the PR title);
  - *flaky*: the same job passed on the same commit in a rerun, or the cause is a known race or timing bound;
  - *infrastructure*: a download, an install, an emulator or the runner;
  - *real*: anything else (build errors, failing tests, fuzz findings, a broken base).
- **First-attempt green** is judged per workflow and commit from attempt 1's jobs; a commit is green when no workflow's first attempt
  failed and none was canceled.
- **Queue time** is a job's `started_at` minus its `created_at`.

## Before

### Rates per workflow and job

Failed executions (not counting cancellations) over executions that reached success or failure, worst first:

| Workflow / job | Failed | Rate | Main causes |
|---|---:|---:|---|
| Docs / `build` | 38 / 284 | 13.4% | decision-record references (24), the diagnostics table (7), API reference errors of one PR (3) |
| MAUI Android / `smoke (API 35)` | 13 / 102 | 12.7% | the app stopped a few seconds after launch on a just-booted emulator (7), adb transport (3), UI tests (2) |
| CI / `build-test (ubuntu-latest)` | 29 / 271 | 10.7% | build errors, `SvgRenderDiffTests` screenshots (5), qpdf download (5) |
| CI / `build-test (macos-latest)` | 26 / 269 | 9.7% | `RasterExportAllocationTests` broken on the base for a day (21), `DeferredDecodeCancellationTests` |
| CI / `blazor-wasm (chrome firefox)` | 19 / 251 | 7.6% | `WebGLBackendTests` (9), the size budget (10) |
| CI / `build-test (windows-latest)` | 18 / 290 | 6.2% | one PR's `FrameTimingTests` (4), WPF `PasswordPromptTests` (4) |
| CI / `size-probes` (three OS) | 24 / 713 | 3.4% | probe sizes past 1% without a re-recorded baseline |
| CI / `verapdf` | 10 / 245 | 4.1% | the corpus snapshot (7) |
| CI / `format` | 11 / 276 | 4.0% | `dotnet format` not run |
| Benchmark gate / `gate` | 78 / 3,271 jobs of the workflow | 2.4% | allocation baseline (56), corpus cases (15), timing (6) |
| CI / `winui` | 4 / 281 | 1.4% | UIA timeout, the sample exiting |
| CI / `conformance-map` | 4 / 265 | 1.5% | citations |
| Render determinism, MAUI UI tests, Android, PR checks | under 1% each | | |

By step, the failing steps were: the CI test steps (63, with the SVG, WPF and Windows Forms steps), the gate's comparison (78), Docs `Build and check
the site` (37), `Run the smoke intent on an emulator` (12), `Browser tests` (20), `Compare with the baseline` of the size probes (20),
the veraPDF test steps (9), `Check formatting` (11), `Install qpdf and poppler-utils` (5), `Set up .NET` (4), `Install Playwright's
WebKit` (2).

### Process failures (166)

| Cause | Jobs | Where |
|---|---:|---|
| Allocation baseline not updated for an intended change | 56 | bench gate |
| Decision-record number in an XML doc, README or page | 24 | Docs (`check-adr-refs.sh`) |
| Size probes grew past 1% | 20 | `size-probes` |
| Corpus-wide total or a new corpus file's `OpenAndWalk` case, and nothing else | 15 | bench gate |
| `dotnet format` not run | 11 | `format` |
| Blazor size budget not raised for intended growth | 10 | `blazor-wasm` |
| veraPDF corpus snapshot not updated | 7 | `verapdf` |
| Diagnostics code table stale | 7 | Docs |
| Conformance row or clause citation | 7 | `conformance-map`, `CitationCheckerTests` |
| API guard (glossary, signature rules) | 4 | `ShippingSurfaceTests` |
| PR title not Conventional Commits | 3 | PR checks |
| Guide snippet out of date | 1 | Docs |

The corpus-wide total (`CorpusBenchmarks.ReadAllCorpusFiles`) and the new `OpenAndWalk` case appeared in 39 of the 72 gate failures
that were not cancellations: every pull request that added a corpus file failed once, then conflicted with the others on the same
lines of `allocations.json`.

### Flaky tests (35, plus 4 counted as real because the rerun was on a new commit)

| Test | Failures | Cause | Status |
|---|---:|---|---|
| `Blazor WebGLBackendTests.The_view_panel_switches_the_viewer_to_WebGL` | 9 | counted ink a second time after waiting for it; the next frame can clear the tile first | fixed in #872 |
| bench gate timing findings | 6 | a slower finding a rerun did not confirm | left (the gate's own reruns) |
| `SvgRenderDiffTests.Page_matches_the_golden_image` | 5 | headless Chromium: "Unable to capture screenshot" | fixed in #872 (retry that error in a new tab) |
| `ContentEditingHandleTests.The_first_change_to_a_signed_document_...` | 4 | the held change resumed on the thread pool and raced the test's polling | fixed in #870 |
| WPF `PasswordPromptTests.Save_as_writes_...` | 4 | temporary folder deleted while the file was open | fixed in batch 7 |
| `DeferredDecodeCancellationTests` | 3 | 10 ms wall-clock bound on every point; 12.2 ms on a macOS runner | #872 held the median point to 10 ms and every point to 20 ms, which a loaded runner still missed; the test now reads no clock (it counts MCU rows after a cancellation requested from inside the decode) |
| `StrokeRenderingTests` (a pen wider than the bitmap) | after the week measured | 4 s wall-clock bound on a paint that takes a tenth of a second; 4.65 s on an Ubuntu runner | the test now counts the edges the strokes give the scan converter (4 a glyph, against 506 without the shortcut it guards), and so does its neighbor with a 15 s bound; the clock could no longer tell the shortcut from its absence (0.7 s without it) |
| WinUI `SampleTests` | 3 | "UIA Timeout" looking up the main window while the sample drew | fixed in #872 |
| MAUI `CompareViewTests`, `PdfToolbarTests` | 2 | scroll and zoom timing | not reproduced; left |
| Artifact uploads (Windows test results, macOS renders) | 2 | upload service | left |

No test is quarantined.

### Infrastructure failures (22)

| Cause | Jobs | Fix |
|---|---:|---|
| MAUI app stopped 5 to 8 s after launch, no crash, no verdict, right after `adb: device offline` | 7 | #871: wait for boot and the package manager, start once more |
| qpdf download (`curl: (22)`) | 5 | #871: `download.sh` with retries, cached |
| `setup-dotnet` download (one outage, four jobs) | 4 | left: the action retries; a GitHub-side outage |
| Android adb transport | 3 | left: the harness already retries transport-only steps (#344) |
| Playwright install | 2 | #871: retries; Uno caches its browsers |
| Lunet's Sass compiler crash | 1 | left |

No emulator failed to boot in the week; #871 adds a boot retry anyway, since a boot failure costs a full rerun of a 60-minute job.

### Real failures (87)

Build errors of the pull request (28); `RasterExportAllocationTests` failing on macOS on the base branch for most of 2026-11-29 (21,
every macOS full run that day); fuzz findings (9: `cff-subset` 4, `sanitize` 3, `tsl-parse`, `fdf-import`); one pull request's
WinForms tests (5); and single failures of tests the pull request changed. These are the checks doing their job, except the broken
base: one red base branch failed every pull request for a day.

### Pull requests needing more than one run

| Measure | Value |
|---|---|
| Pull-request branches with CI runs | 128 |
| Needed more than one CI run (a push or a rerun) | 92 (72%) |
| Had a manual rerun | 27 (21%) |
| CI runs (commits) per branch | median 2, mean 2.4 |
| First CI run of the branch red | 45 |
| Commits whose first attempt failed, by cause | process only 77, real only 19, flaky or infrastructure only 20, mixed 45 |

## Queue time

| Runner | Jobs | Median wait | p90 | p99 | Max | Over 30 min | Over 60 min |
|---|---:|---:|---:|---:|---:|---:|---:|
| ubuntu | 9,592 | 5.0 min | 26.4 | 56.3 | 98.9 | 777 | 62 |
| macos | 1,588 | 5.8 min | 23.6 | 46.4 | 72.0 | 95 | 6 |
| windows | 1,490 | 3.0 min | 12.1 | 23.4 | 33.5 | 3 | 0 |
| all | 12,670 | 4.7 min | 24.2 | 54.4 | 98.9 | 875 | 68 |

Per run, the longest wait passed 30 minutes in 85 of 299 CI runs and 57 of 292 benchmark-gate runs; it passed an hour in 9 and 11.
Up to 121 jobs ran at once.

Where the runner time goes, per pushed commit (median 46 jobs, 370 runner minutes; attempt 1):

| Jobs | Per commit | Minutes per commit |
|---|---:|---:|
| Benchmark gate `measure` shards (times, 8 shards, on hot-path pull requests) | 3.6 | 84 |
| CI `fuzz-smoke` (6 shards) | 5.1 | 49 |
| Benchmark gate `measure, AVX-512 off` (6 shards) | 2.7 | 44 |
| Benchmark gate `allocations` (4 shards) | 3.7 | 26 |
| CI `build-test` (three OS) | 2.8 | 30 |
| Everything else | 28 | 137 |

Jobs of superseded runs that were canceled used 17,463 of about 123,000 runner minutes (14%).

Concurrency groups that cancel superseded runs **already exist** on every pull-request workflow (`ci.yml`, `bench-gate.yml`,
`docs.yml`, `pr-checks.yml`, `render-determinism.yml`, `android.yml`, `maui-android.yml`, `maui-ui.yml`; `blazor-wasm.yml` and
`uno.yml` run inside CI's group). The queue comes from the fan-out of each push and from parallel agents pushing at once, not from
stale runs piling up.

### Proposal: a lighter tier on pull requests into release and integration branches (needs the owner's OK)

Keep on every pull request what catches most real failures: `plan`, `build-test` on the three systems, `format`, `conformance-map`,
`api-surface`, `verapdf`/`mustang` when affected, the `allocations` shards of the bench gate, Docs, and the viewer jobs their change
affects. Move the rest to the integration branch's merge pull request (`integration/*` into `release/*`), `main` and the nightly:

| Moved | Today, per commit | Still runs |
|---|---:|---|
| Benchmark gate `measure` and `measure, AVX-512 off` (times) | 128 min, 6.3 jobs | `perf` label; pull requests into `main`; integration merge; nightly |
| `fuzz-smoke` cut to the targets whose code changed (60 s each), the others not run | about 35 of 49 min, about 4 of 5 jobs | `fuzz.yml` weekly; integration merge runs all six shards |
| MAUI Android, MAUI UI tests, Android emulator | 7 min, 1.3 jobs | integration merge; weekly |
| `size-probes` on macOS and Windows (Linux stays) | 10 min, 1.5 jobs | integration merge; `main` |

Expected effect, from the week's figures: about 50% fewer runner minutes per pull-request commit (370 to about 190) and about 13 fewer
jobs (46 to about 33). The queue is shared, so waits should shrink at least in proportion; the 28% of CI runs that waited more than
30 minutes for a job should become rare. What it costs: a timing regression in a hot path is found at the integration merge instead
of in its own pull request, so the merge needs bisecting when it fails. The `perf` label keeps the per-pull-request measurement for
changes that need it.

Also proposed: the `ci` roll-up job could skip itself in a canceled run (as #871 does for the gate), which would remove the red `ci`
check on superseded commits. It is left as it is because the roll-up is meant to become a required check, and a skipped required
check counts as passing.

## Fixes

| PR | What | Removes, in the week measured |
|---|---|---|
| #871 | `download.sh` (checksummed, retried, cached) for qpdf, veraPDF and Mustang; `retry.sh` for Playwright and apt; Uno caches its browsers; an emulator that does not boot is booted once more; the MAUI smoke run waits for a booted device and starts the app once more after a silent exit; the gate job does not run in a canceled run | 67 canceled-run gate failures, about 14 infrastructure failures |
| #872 | `WebGLBackendTests`, `SvgRenderDiffTests`, `DeferredDecodeCancellationTests`, WinUI `SampleApp` | about 20 flaky failures |
| #873 (owner's OK) | `ReadAllCorpusFiles` out of the exact allocation comparison; a new corpus file's `OpenAndWalk` case is a notice until it is recorded | 15 gate failures on their own, and the conflicts on `allocations.json` |
| #870 (separate) | `ContentEditingHandleTests` | 4 |
| later (#839) | the gate measures allocations in a no-GC region: `DocumentBuilderBenchmarks.HelloFlow` read 4,682,552 or 4,683,016 bytes for the same commit, because a collection between two calls drops the runtime's weakly held reflection caches and the next call rebuilds them (464 bytes) | gate failures on pull requests that change no allocation (after the week measured) |
| this PR | a pre-push checklist in the `picking-up-an-issue` skill: format, `check-adr-refs.sh`, the diagnostics table, `ConformanceCheck --citations`, the PR title, and which CI-recorded figures the change moves | up to 53 process failures, when followed |

Every job already had `timeout-minutes`.

This report's own pull request (#875) is one more example: its first Docs run failed `check-adr-refs.sh`, because three lines of
this report named that check's subject in the words the check looks for. The check had passed locally, run before the report's last
edits; the checklist above is meant to run on what is pushed.

### Proposal: the veraPDF corpus snapshot (needs the owner's OK)

`CorpusVeraPdfValidationTests` snapshots every disagreement between veraPDF and Broadside, and a summary line per profile that counts
files ("PDF/A-2B: 212 files, ..."). Any new corpus file changes those counts, so every pull request that adds a corpus file fails the
`verapdf` job once even when the new file has no disagreement (7 failures in the week), and the parallel pull requests then conflict
on the same summary lines. Proposed:

1. Drop the file counts from the snapshot's summary lines (keep them in the test output). A new file with no disagreement then changes
   nothing.
2. A disagreement on a file that has no line in the snapshot yet is written to the job summary as "pending triage" and does not fail;
   a changed or vanished line for a file the snapshot already has still fails. The pending lines join the snapshot at the next
   integration merge, with their triage issue, as baseline lines do in #873.

Point 1 alone removes most of these failures and changes no verdict; point 2 changes when a new disagreement must be triaged.

### Proposal: accepting CI-recorded figures (needs the owner's OK)

What still fails correct code after all of the above is almost all figures only the CI runner can record: the allocation baseline (39
commits in the week), the size probes (9) and the Blazor size budget (8). An author who intends the change must wait for the red run,
download the artifact, commit it and push again: two runs at least, for every such change. Options:

- a label (say `accept-baselines`) set before the push: with it, the gate, the size probes and the size budget report their changes
  as notices, and a follow-up job commits the run's re-recorded `allocations.json`, `sizes.json` and budget to the pull request's
  branch (the change stays in the diff for review; the commit's own run then compares exactly against it);
- or failing only on growth for the size probes and the size budget, with shrinkage a notice (the allocation gate's exactness, a
  deliberate rule, would stay).

With the first option, the projection below rises to 93% of correct commits green on the first run.

## After

Projected on the same week, counting a commit green when every failure it had is one a fix removes:

| | All commits | Commits with no real failure |
|---|---:|---:|
| Measured | 36% (92 / 253) | 45% (92 / 205) |
| With #870, #871, #872, #873 | 44% | 54% |
| and the pre-push checklist followed | 57% | 69% |
| and the veraPDF proposal | 58% | 71% |
| and accepting CI-recorded figures by label | 76% | 93% |

To be measured once the fixes have merged: the first-run green rate of the next 20 pull requests whose code is correct, by the same
method, added to this report.
