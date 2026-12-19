# web-platform-tests (vendored test data)

Two parts of web-platform-tests, used by `Html5libTreeConstructionTests` and `WptPrintReftests` (issue #980). Data only: nothing here
is executed, and the HTML files are converted by Broadside, never opened in a browser.

- Source: https://github.com/web-platform-tests/wpt
- Commit: `2d70cebd206d0d5f7ad8b62710aff8692ae3ab96` (2026-12-18)
- Fetched: 2026-12-18, file by file through the GitHub contents API at that commit
- License: 3-Clause BSD, in `LICENSE.md` (copied unchanged from the repository root)

What was copied, unchanged, keeping the repository's paths:

- `html/syntax/parsing/resources/*.dat` (62 files, 480 KB): the html5lib tree-construction tests, maintained in web-platform-tests
  since they moved from html5lib-tests in June 2026. Their JavaScript wrappers are not copied.
- `css/css-page/**` and `css/css-break/**` (96 files, 70 KB): 51 print reftests and their 45 references. The subset is limited to
  what `Broadside.Html` claims: `@page` size and margins, margin boxes with counters, `:first`, `:left` and `:right` pages, named pages,
  forced breaks, `break-*` and page fragmentation, and tables. Tests that need script, iframes, writing modes, floats, positioning,
  multi-column or flex layout in the test itself were left out. No support files (fonts, images, scripts) are needed by the tests
  copied.

The print reftests (https://web-platform-tests.org/writing-tests/print-reftests.html) are rendered on the harness's default page,
5 by 3 inches with 0.5 inch margins, unless a test sets its own. Cases the subset fails are listed with their reasons in
`../html5lib-tree-construction.expected-failures.txt` and `../wpt-print-reftests.expected-failures.txt`.

To update: fetch the same paths at a newer commit into an empty directory, copy them over these, update the commit above, run the
tests, and review the lists' diffs.
