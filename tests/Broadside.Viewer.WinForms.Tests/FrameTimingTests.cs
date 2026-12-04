using System.Diagnostics;
using Broadside.TestSupport;

namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms view's frames on its UI thread (#833, as the MAUI shell's frame-timing tests measure #357): a settled frame, the
/// controller's work and the painting together, allocates nothing; and scrolling a long document keeps each frame short. The second is
/// explicit: it measures wall-clock time, so it prints numbers instead of failing on a slow runner
/// (<c>dotnet test --filter FrameTiming -- --explicit on</c>).
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class FrameTimingTests
{
    public static TheoryData<string, double> Documents => new()
    {
        { Path.Combine(Environment.GetEnvironmentVariable("BROADSIDE_CORPUS_DIR") ?? "", "pdfjs", "tracemonkey.pdf"), 40 },
        { Path.Combine(Environment.GetEnvironmentVariable("BROADSIDE_CORPUS_DIR") ?? "", "pdfjs", "issue5567.pdf"), 25 },
    };

    [Fact]
    public void A_settled_frame_allocates_nothing() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(ManyPagesDocument.Create(3), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        using var bitmap = new System.Drawing.Bitmap(view.ClientSize.Width, view.ClientSize.Height);
        using System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap);

        // Each is measured after a warm-up, as the fewest bytes of several calls (Allocations.Measure): the first calls run unoptimized
        // code, which allocates what the optimizing JIT does not (#855). The paint's warm-up is longer, as it is the slower call. Neither makes a tile, item, brush or event argument per frame.
        Action frame = () => view.RunFrame();
        Action paint = () => view.PaintFrame(graphics);
        Assert.Equal(0, Allocations.Measure(frame));
        Assert.Equal(0, Allocations.Measure(paint, warmUpCalls: 100));
    });

    [Theory(Explicit = true)]
    [MemberData(nameof(Documents))]
    public void Scrolling_keeps_every_frame_under_16_ms(string path, double step) => Sta.Run(async () =>
    {
        Assert.SkipUnless(File.Exists(path), $"{path} is missing (set BROADSIDE_CORPUS_DIR)");
        await using DocumentSession session = DocumentSession.Open(path, Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session, 600, 900);
        PdfView view = host.View;
        using var bitmap = new System.Drawing.Bitmap(view.ClientSize.Width, view.ClientSize.Height);
        using System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap);

        // Each frame: a wheel step, the controller's frame and the paint, as the frame timer and WM_PAINT run them; between frames the
        // message loop runs the tiles' continuations.
        var frames = new List<double>();
        double lastY = double.NaN;
        int still = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(90) && still <= 30)
        {
            long start = Stopwatch.GetTimestamp();
            view.ScrollBy(0, step);
            view.RunFrame();
            view.PaintFrame(graphics);
            frames.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Task.Delay(15, TestContext.Current.CancellationToken);
            double y = view.Controller.Input!.Viewport.Y;
            still = y == lastY ? still + 1 : 0;
            lastY = y;
        }

        double[] sorted = [.. frames.Order()];
        string summary = $"{Path.GetFileName(path)}: {sorted.Length} frames, mean {sorted.DefaultIfEmpty().Average():F2} ms, "
            + $"p99 {(sorted.Length == 0 ? 0 : sorted[(int)(sorted.Length * 0.99)]):F1} ms, max {(sorted.Length == 0 ? 0 : sorted[^1]):F1} ms, "
            + $"{sorted.Count(ms => ms > 16)} over 16 ms";
        TestContext.Current.TestOutputHelper?.WriteLine(summary);
        Console.WriteLine(summary);
    });
}
