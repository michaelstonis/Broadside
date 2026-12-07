---
title: "Versioning and support"
---

# Versioning and support

How Broadside's packages are numbered, what each kind of release promises, how long a 1.x release gets fixes, and where the
notes for each release come from.

## One version for every package

Every package built from this repository (`Broadside`, `Broadside.Rendering`, the rendering backends, the font packages,
`Broadside.Layout` and the viewers) carries the same version, taken from a git tag by [MinVer](https://github.com/adamralph/minver).
A tag `v1.2.3` produces packages `1.2.3`. Pushing a `v*` tag runs the release workflow, which builds, tests and packs every
package and publishes them to NuGet.org together, so a set of Broadside packages with the same version always came from the same
commit. A build from a commit without a tag gets a pre-release version above the last tag (for example `1.1.1-preview.0.<height>`
after `v1.1.0`), which is never published.

## Kinds of release

| Kind | Tag | Example | What it promises |
|---|---|---|---|
| Release | `vMAJOR.MINOR.PATCH` | `v1.1.0`, `v1.2.1` | [Semantic Versioning 2.0](https://semver.org): see below. |
| Preview (before 1.x) | `v0.N.0-preview.M` | `v0.1.0-preview.10` | Nothing about compatibility: any preview could change or remove public API. |
| Release candidate | `vMAJOR.MINOR.PATCH-rc.N` | `v1.0.0-rc.1`, `v1.1.0-rc.1` | The API and features of the coming release, published for testing before it. Only fixes land between candidates. |

Broadside 1.x is stable. Its first stable release is 1.1.0: `v1.0.0` was never tagged, so 1.1.0 follows the 1.0 candidate,
`1.0.0-rc.1`, after a candidate of its own, `1.1.0-rc.1`. A minor or major release may ship one or more candidates first; a
patch release does not. The previews and the candidates are pre-releases (a `-` suffix): their GitHub releases are marked as
pre-releases and NuGet shows their packages as pre-release. Stable releases install without `--prerelease`.

## Semantic Versioning from 1.0

From 1.0 on, the version says what an upgrade can break:

- **Patch** (`1.2.0` to `1.2.1`): fixes only. No public API is added or removed.
- **Minor** (`1.2.1` to `1.3.0`): new features and new public API, plus fixes. Nothing public is removed or changed incompatibly.
- **Major** (`1.x` to `2.0.0`): the only kind of release that may break compatibility.

There are no breaking changes within 1.x. A breaking change is one that stops code built against an earlier 1.x version from
compiling or running as documented: removing or changing a public type or member (each package's public API is tracked in its
`PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, and the build fails on an undeclared change), or changing documented
behavior. Reading untrusted files stays lenient as documented; a repair that records a new diagnostic is not a breaking change.

Every `dotnet pack` also compares each package with the previous release on NuGet.org (package validation, with the baseline set by
`PackageValidationBaselineVersion` in `src/Directory.Build.props`) and fails on a breaking change; within 1.x no break is
suppressed. The baseline for 1.1.0 and its candidates is `1.0.0-rc.1`, the last version published before them, which already carried the frozen 1.x
API; from 1.1.0 on it is the previous stable release. A package that has never been published leaves the baseline empty until its
first release.

## Support

Broadside is maintained on a best-effort basis, with no guaranteed support windows or response times.

- **Fixes ship in the latest release.** Older releases are not patched; upgrade to get a fix. Within 1.x, Semantic Versioning
  makes upgrading safe.
- **No breaking changes within 1.x**, as above.

How to report a vulnerability, and which versions are supported now, is in
[`SECURITY.md`](https://github.com/michaelstonis/Broadside/blob/main/SECURITY.md).

## Release notes and the changelog

Every release has notes generated from the history, not written by hand:

- Each pull request's title follows [Conventional Commits](https://www.conventionalcommits.org) (`type(scope): summary`, see
  [Contributing](contributing.md)), and that title is what lands on the target branch. A check fails pull requests whose title
  does not follow it.
- `tools/ReleaseNotes` reads the titles merged since the previous `v*` tag and groups them by type (features, fixes, performance,
  documentation and so on), then by scope. Breaking changes come first: titles with a `!` after the type, commits with a
  `BREAKING CHANGE:` footer, and any public API that was removed. The notes end with the public API diff: per package, the API
  entries added and removed, and a link to the full diff.
- The release workflow writes these notes into its job summary on every run, including dry runs, and uses them as the body of
  the GitHub release.
- [`CHANGELOG.md`](https://github.com/michaelstonis/Broadside/blob/main/CHANGELOG.md) accumulates the same notes, newest release
  first.

To see the notes for what is merged but not yet released, run from a clone with its tags:

```sh
dotnet run --project tools/ReleaseNotes
```

## Making a release

1. Create the release branch `release/<version>` from the integration branch and merge `main` into it.
2. Raise `PackageValidationBaselineVersion` in `src/Directory.Build.props` to the previous release, clear the empty baseline of any
   package that release published for the first time, and move every package's `PublicAPI.Unshipped.txt` entries into its
   `PublicAPI.Shipped.txt` (a `*REMOVED*` entry cannot occur within 1.x: the API guards reject it).
3. Add the release's section to the changelog and commit it:
   `dotnet run --project tools/ReleaseNotes -- --version <version> --changelog CHANGELOG.md --output /dev/null`, then
   `git commit -am "chore(release): changelog for <version>"`.
4. Open a pull request into `main` titled `release: v<version>` with a short summary of the highlights. The release notes list
   the pull requests it brings in, not the release pull request itself.
5. After it is merged, the owner tags the merge commit (`git tag -a v<version> -m v<version>`) and pushes the tag. The release
   workflow publishes the packages and creates the GitHub release with the notes.

A dry run of the release workflow (Actions, Release, Run workflow, with `dry_run` checked) builds, tests and packs everything and
shows the notes since the last tag in its summary, without publishing.
