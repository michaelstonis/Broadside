using BenchmarkDotNet.Attributes;
using Broadside.Images;
using Broadside.TestSupport;

namespace Broadside.Benchmarks;

/// <summary>
/// Mixed raster content segmentation of a synthesized 1275 x 1650 RGB scan (Letter at 150 dpi) into a text mask and 850 x 1100
/// color layers (ISO 32000-2 §8.9.6.3). A codec-grade hot path: <c>Allocated</c> must read <c>-</c>;
/// <c>Broadside.Tests.Images.MrcAllocationTests</c> fails the build if it does not.
/// </summary>
[MemoryDiagnoser]
public class MrcSegmentBenchmarks
{
    private const int Width = 1275;
    private const int Height = 1650;
    private const int LayerWidth = 850;
    private const int LayerHeight = 1100;

    private byte[] _scan = [];
    private byte[] _mask = [];
    private byte[] _background = [];
    private byte[] _foreground = [];

    [GlobalSetup]
    public void Setup()
    {
        _scan = ScanSamples.Scan(Width, Height, 3).Samples;
        _mask = new byte[MrcSegmenter.MaskStride(Width) * Height];
        _background = new byte[LayerWidth * LayerHeight * 3];
        _foreground = new byte[LayerWidth * LayerHeight * 3];
        if (Segment() == 0)
        {
            throw new InvalidOperationException("The scan has no text.");
        }
    }

    [Benchmark]
    public long Segment() =>
        MrcSegmenter.Segment(_scan, Width, Height, 3, 30, 1, LayerWidth, LayerHeight, _mask, _background, _foreground);
}
