using Microsoft.Playwright;

namespace Broadside.Viewer.Blazor.BrowserTests;

/// <summary>
/// Labs recipes in the published, AOT-compiled sample that read a <c>PdfColor</c> through a generic interface (#902): the chart
/// palette (<c>IReadOnlyList&lt;PdfColor&gt;</c>) and an SVG gradient's stops (<c>IReadOnlyList&lt;PdfGradientStop&gt;</c>). Code
/// compiled ahead of time for WebAssembly returned such a color with no components while it stored them in an inline array, and
/// the canvas refused it ("The colour has 0 components; its space has 3."); the interpreter and desktop .NET never did.
/// </summary>
public sealed class LabsTests(BrowserHost host)
{
    private static readonly PageWaitForFunctionOptions Slow = new() { Timeout = 120_000 };

    [Fact]
    public async Task The_charts_recipe_draws_with_the_default_palette()
    {
        IPage page = await OpenLabsAsync();
        string summary = await RunAsync(page, "create", "charts");

        Assert.StartsWith("Three charts in the default palette", summary, StringComparison.Ordinal);
        await WaitForDocumentAsync(page, "charts.pdf");
    }

    [Fact]
    public async Task The_svg_badge_recipe_imports_a_gradient()
    {
        IPage page = await OpenLabsAsync();
        string summary = await RunAsync(page, "pages", "svg");

        Assert.StartsWith("An SVG badge imported once as a form XObject", summary, StringComparison.Ordinal);

        // The badge's fill is a linear gradient; an importer that could not write it would say so in a diagnostic listed here.
        Assert.Equal(0, await page.Locator("[data-labs-result=svg] [data-labs-details]").CountAsync());
        await WaitForDocumentAsync(page, "textbook-approved.pdf");
    }

    private async Task<IPage> OpenLabsAsync()
    {
        BrowserHost.RequireApp();
        IBrowser browser = await host.GetBrowserAsync("chromium");
        IBrowserContext context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1280, Height = 900 } });
        IPage page = await context.NewPageAsync();
        await page.GotoAsync(host.AppAddress.ToString());
        await WaitForDocumentAsync(page, "textbook.pdf");
        await page.Locator("[data-panel-button=labs]").ClickAsync();
        await page.Locator("[data-sheet=labs]").WaitForAsync();
        return page;
    }

    // Runs a recipe and returns its summary; a recipe that throws shows its message instead, which fails the test with that message.
    private static async Task<string> RunAsync(IPage page, string group, string recipe)
    {
        await page.Locator($"[data-labs-group={group}]").ClickAsync();
        await page.Locator($"[data-recipe={recipe}]").ClickAsync();
        await page.WaitForFunctionAsync(
            "recipe => document.querySelector(`[data-labs-result=${recipe}]`) !== null || (document.querySelector('.message')?.textContent ?? '').includes('failed')",
            recipe,
            Slow);
        if (await page.Locator($"[data-labs-result={recipe}]").CountAsync() == 0)
        {
            Assert.Fail(await page.Locator(".message").InnerTextAsync());
        }

        return await page.Locator($"[data-labs-result={recipe}] [data-labs-summary]").InnerTextAsync();
    }

    private static async Task WaitForDocumentAsync(IPage page, string name)
    {
        await page.WaitForFunctionAsync("name => document.querySelector('.topbar .name')?.textContent === name", name, Slow);
        await page.WaitForFunctionAsync(
            "() => { const v = document.querySelector('.bs-viewer'); return v && Number(v.dataset.pageCount) > 0 && Number(v.dataset.tilesPresented) > 0; }", null, Slow);
    }
}
