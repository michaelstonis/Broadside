using System.Text.RegularExpressions;
using Broadside.Layout.Flow;
using Broadside.Rendering;

namespace Broadside.Html.Tests.Conformance;

/// <summary>
/// A subset of the web-platform-tests print reftests, vendored under <c>Conformance/wpt/css</c>, limited to what the converter claims:
/// paged media (<c>@page</c> size, margins and margin boxes, <c>:first</c>, left and right pages), page breaks and fragmentation, and
/// tables. Each test and its reference are converted with the page the WPT print harness uses when a test sets none (5 by 3 inches,
/// 0.5 inch margins), every page of both is rendered through the software rasterizer at one device pixel per CSS pixel, and the pages
/// are compared (the pages a <c>reftest-pages</c> meta names, otherwise all): a <c>match</c> reference must have as many pages and the same pixels, a <c>mismatch</c> reference must differ. The
/// tests the subset fails are listed with their reasons in <c>wpt-print-reftests.expected-failures.txt</c>.
/// </summary>
public sealed partial class WptPrintReftests
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["reference-layout"] = "the reference draws the expected page with layout the subset does not implement (grid, flex, flow-root, floats or absolute positioning), so it cannot stand in for the test",
        ["page-selector-geometry"] = "size and margins in @page :first, :left and :right are not applied (reported as HtmlCssRuleUnsupported); only their margin boxes are",
        ["canvas-background"] = "the background of the root and body elements is not propagated to the page canvas (CSS 2.1 §14.2)",
        ["viewport-units"] = "vw and vh are not resolved against the page area",
        ["page-area-size"] = "width and height in @page (the page area of an overconstrained page box) are not applied",
        ["minimum-page-size"] = "a page side shorter than 72 pt (1 in) is raised to 72 pt",
        ["margin-break"] = "a block-start margin taller than the room left on the page does not move the content to the next page",
        ["empty-page-after-break"] = "an empty block after a forced break starts no new page",
        ["table-fragmentation"] = "a table row taller than the page is not split across pages, and border-spacing and padding on the table are not drawn",
    };

    /// <summary>The page the WPT print reftest harness prints on: 5 by 3 inches with 0.5 inch margins.</summary>
    private static readonly PageSetup HarnessPage = new(5 * 72, 3 * 72, new PageMargins(36));

    /// <summary>A channel difference larger than this counts the pixel as different (antialiasing of edges at fractional positions).</summary>
    private const int Tolerance = 16;

    private static readonly string Directory = Path.Combine(ExpectedFailures.Root, "wpt");

    [Fact]
    public void The_wpt_print_reftest_subset_passes_except_for_the_listed_tests()
    {
        var cases = new List<string>();
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in System.IO.Directory.GetFiles(Path.Combine(Directory, "css"), "*-print.html", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string id = Path.GetRelativePath(Directory, file).Replace('\\', '/');
            cases.Add(id);
            string? failure;
            try
            {
                failure = Run(file);
            }
            catch (Exception exception) when (exception is not Xunit.Sdk.IAssertionException)
            {
                failure = $"threw {exception.GetType().Name}: {exception.Message}";
            }

            if (failure is not null)
            {
                failures[id] = failure;
            }
        }

        ExpectedFailures list = ExpectedFailures.Load(
            "wpt-print-reftests.expected-failures.txt",
            "Tests of the WPT print reftest subset (wpt/css) that the HTML print subset fails, with the reason.\nChecked by WptPrintReftests: a test that fails and is not listed, or is listed and passes, fails the test.",
            Reasons);
        // Each listed test was reviewed by hand; a new failure is recorded as "unreviewed", which the list refuses until it is given a reason.
        (int passed, int expectedFailures) = list.Check(cases, failures, _ => "unreviewed");
        TestContext.Current.SendDiagnosticMessage($"WPT print reftests: {cases.Count} tests, {passed} passed, {expectedFailures} expected failures");
    }

    /// <summary>Runs one reftest; null when it passes, otherwise how it failed.</summary>
    private static string? Run(string file)
    {
        string html = File.ReadAllText(file);
        Match reference = ReferenceLink().Match(html);
        Assert.True(reference.Success, $"{file} names no reference.");
        bool match = reference.Groups["rel"].Value.Equals("match", StringComparison.OrdinalIgnoreCase);
        string referenceFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, reference.Groups["href"].Value));

        string referenceHtml = File.ReadAllText(referenceFile);
        List<Page> test = Select(Render(html, file), html);
        List<Page> expected = Select(Render(referenceHtml, referenceFile), referenceHtml);
        string? difference = Compare(test, expected);
        return match
            ? difference
            : difference is null ? "renders the same as its mismatch reference" : null;
    }

    private sealed record Page(int Width, int Height, byte[] Pixels);

    /// <summary>The pages a document's <c>reftest-pages</c> meta names (1-based numbers and ranges), or every page.</summary>
    private static List<Page> Select(List<Page> pages, string html)
    {
        Match meta = ReftestPages().Match(html);
        if (!meta.Success)
        {
            return pages;
        }

        var selected = new List<Page>();
        foreach (string part in meta.Groups["pages"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] range = part.Split('-', StringSplitOptions.TrimEntries);
            int first = range[0].Length == 0 ? 1 : int.Parse(range[0], System.Globalization.CultureInfo.InvariantCulture);
            int last = range.Length == 1 ? first : range[1].Length == 0 ? pages.Count : int.Parse(range[1], System.Globalization.CultureInfo.InvariantCulture);
            for (int number = first; number <= last; number++)
            {
                // A page the document does not have is a page the comparison is missing.
                selected.Add(number <= pages.Count ? pages[number - 1] : new Page(0, 0, []));
            }
        }

        return selected;
    }

    private static List<Page> Render(string html, string path)
    {
        var options = new HtmlOptions { BaseUri = new Uri(path), DefaultPage = HarnessPage };
        using PdfDocument document = HtmlConverter.Create(html, options);
        using var stream = new MemoryStream();
        document.Save(stream);
        using PdfDocument reopened = PdfDocument.Open(stream.ToArray());
        using var rasterizer = new SoftwareRasterizer();
        var pages = new List<Page>();
        foreach (PdfPage page in reopened.Pages)
        {
            // One device pixel per CSS pixel: 96 per inch.
            using Bitmap bitmap = rasterizer.Render(page, new RenderOptions().WithScale(96.0 / 72.0));
            byte[] pixels = new byte[bitmap.Width * bitmap.Height * 4];
            for (int y = 0; y < bitmap.Height; y++)
            {
                bitmap.GetRow(y).CopyTo(pixels.AsSpan(y * bitmap.Width * 4));
            }

            pages.Add(new Page(bitmap.Width, bitmap.Height, pixels));

        }

        return pages;
    }

    private static string? Compare(List<Page> test, List<Page> reference)
    {
        if (test.Count != reference.Count)
        {
            return $"{test.Count} pages; the reference has {reference.Count}";
        }

        for (int i = 0; i < test.Count; i++)
        {
            Page a = test[i];
            Page b = reference[i];
            if (a.Width != b.Width || a.Height != b.Height)
            {
                return $"page {i + 1} is {a.Width} x {a.Height} px; the reference's is {b.Width} x {b.Height} px";
            }

            int differing = 0;
            int first = -1;
            for (int p = 0; p < a.Pixels.Length; p += 4)
            {
                for (int c = 0; c < 4; c++)
                {
                    if (Math.Abs(a.Pixels[p + c] - b.Pixels[p + c]) > Tolerance)
                    {
                        differing++;
                        first = first < 0 ? p / 4 : first;
                        break;
                    }
                }
            }

            if (differing > 0)
            {
                return $"page {i + 1}: {differing} pixels differ, the first at ({first % a.Width}, {first / a.Width})";
            }
        }

        return null;
    }

    [GeneratedRegex("""<meta\s+name=["']?reftest-pages["']?\s+content=["'](?<pages>[^"']*)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex ReftestPages();

    [GeneratedRegex("""<link\s+rel=["']?(?<rel>match|mismatch)["']?\s+href=["']?(?<href>[^"'\s>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceLink();
}
