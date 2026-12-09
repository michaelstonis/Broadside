# Getting from the release candidate to 1.1.0

> [!NOTE]
> `v1.0.0` was never tagged. The owner made 1.1.0 the first stable release. The steps that were planned for 1.0.0 have already landed on `release/1.1.0`: the package validation baseline moved to `1.0.0-rc.1`, every `CompatibilitySuppressions.xml` file was deleted, and every `PublicAPI.Unshipped.txt` entry moved to `PublicAPI.Shipped.txt`. Like 1.0, 1.1.0 ships a release candidate first: `v1.1.0-rc.1`, with its [notes](v1.1.0-rc.1-notes.md) and [gate checklist](v1.1.0-rc.1-gate.md).

There is no fixed soak period and no formal sign-off. The owner tags `v1.1.0` once the candidate has seen enough real-world use and no release-blocking issue (listed below) is open.

Every package ships at 1.1.0 together, the viewer packages included.

## What would hold 1.1.0 back

Any of these issues means shipping another candidate (`v1.1.0-rc.2`, and so on) instead of 1.1.0:

1. **A crash on reading.** Opening, rendering or extracting text from a file, even a damaged one, does any of these:
   - throws an unhandled exception outside strict mode;
   - hangs;
   - goes past the documented resource limits.
2. **Data loss on save.** A save writes a file that does not open, or changes content the caller did not edit.
3. **A security issue** that [`SECURITY.md`](../../SECURITY.md) puts in scope.
4. **A broken install.** A Broadside package fails to restore, build or run in a fresh project on Linux, Windows or macOS.
5. **A public API defect that needs a breaking change.** Once 1.1.0 ships, a break has to wait for 2.0, so fixing it in a candidate is cheaper.

Only fixes land between candidates. Anything else goes to a later 1.x release. If it limits what 1.1 does, it is added to the [known limitations](../known-limitations.md).

## How a candidate is tagged

1. On `release/1.1.0`, add the changelog section and commit it:

   ```sh
   dotnet run --project tools/ReleaseNotes -- --version 1.1.0-rc.N --changelog CHANGELOG.md --output /dev/null
   ```

2. Open the pull request into `main`, titled `release: v1.1.0-rc.N`.
3. Run the release workflow's dry run on the branch:

   ```sh
   gh workflow run release.yml --ref release/1.1.0 -f dry_run=true
   ```

4. Merge the pull request.
5. Tag the merge commit and push the tag:

   ```sh
   git tag -a v1.1.0-rc.N -m v1.1.0-rc.N
   git push origin v1.1.0-rc.N
   ```

   Pushing the tag publishes to NuGet.org, so only the owner pushes tags.

## How the owner tags v1.1.0

1. Merge `main` into `release/1.1.0`.
2. Add the changelog section:

   ```sh
   dotnet run --project tools/ReleaseNotes -- --version 1.1.0 --changelog CHANGELOG.md --output /dev/null
   ```

3. Move any `PublicAPI.Unshipped.txt` entries that a fix added into `PublicAPI.Shipped.txt`.
4. Open the pull request into `main`, titled `release: v1.1.0`.
5. Run the dry run.
6. Merge the pull request, then tag the merge commit `v1.1.0` and push the tag.
7. Run the [install check](v1.1.0-rc.1-notes.md#install-check) with `--version 1.1.0`.

## The package validation baseline

`PackageValidationBaselineVersion` in `src/Directory.Build.props` names `1.0.0-rc.1` for 1.1.0 and its candidates.

In the first release after 1.1.0, set it to `1.1.0`. From then on, any break fails `dotnet pack`.
