using System.Diagnostics;
using Broadside.TestSupport;

namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms view's frames on its UI thread (#833, as the MAUI shell's frame-timing tests measure #357): a settled frame, the
/// controller's work and the painting together, allocates nothing; and scrolling a long document keeps each frame short. The second is
/// explicit: it measures wall-clock time, so it prints numbers instead of failing on a slow runner
/// (<c>dotnet test --filter FrameTiming -- --explicit on</c>).
/// </summary>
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
        for (int i = 0; i < 5; i++)
        {
            view.RunFrame();
            view.PaintFrame(graphics);
        }

        // The controller's frame allocates nothing; the paint allocates no more than what GDI+'s wrappers do, a few bytes a frame
        // whatever the document (no tile, item or brush is made per frame).
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            view.RunFrame();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            view.PaintFrame(graphics);
        }

        long painted = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current.TestOutputHelper?.WriteLine($"{painted / 100.0:F0} bytes per paint");
        Assert.True(painted <= 100 * 256, $"a settled paint allocates {painted / 100.0:F0} bytes");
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
