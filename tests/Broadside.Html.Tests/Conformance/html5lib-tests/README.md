# html5lib-tests (vendored test data)

The tokenizer tests of the html5lib project, used by `Html5libTokenizerTests` (issue #980). Data only: nothing here is executed.

- Source: https://github.com/html5lib/html5lib-tests
- Commit: `c5495c539ca8a79c3c5107f5f14010bcff9a35d5` (2026-11-05)
- Fetched: 2026-12-18, as the commit's archive from GitHub
- License: MIT, in `LICENSE` (copied unchanged from the repository root)

What was copied, unchanged: `LICENSE` and the 14 `tokenizer/*.test` files (1.6 MB). Nothing else of the repository is used: the
encoding, serializer and lint parts are not needed, and the tree-construction tests moved to web-platform-tests in June 2026 (they are
vendored from there, see `../wpt/README.md`).

The format is described in the repository's `tokenizer/README.md`. Cases the print subset fails are listed with their reasons in
`../html5lib-tokenizer.expected-failures.txt`; `ExpectedFailures.cs` explains how the list is checked and re-recorded.

To update: download the archive of a newer commit into an empty directory, copy the same files over these, update the commit above, run
the tests, and review the list's diff.
