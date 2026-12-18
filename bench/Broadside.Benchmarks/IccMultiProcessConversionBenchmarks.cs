using BenchmarkDotNet.Attributes;
using Broadside.Graphics;
using Broadside.Objects;
using Broadside.TestSupport;

namespace Broadside.Benchmarks;

/// <summary>
/// Converts a 1-megapixel image's worth of 8-bit samples through the processing elements of a DToB tag (ISO 32000-2 §8.6.5.5;
/// ICC.1:2022 §8.10.2 a), §10.16 multiProcessElementsType), as an image decoder converts rows, to 8-bit RGB: the profiles of
/// <c>tests/Broadside.Fuzz/Seeds/icc-profile/</c>, <c>mpe-rgb.icc</c> (DToB1: a curve set of segmented curves with a sampled segment,
/// then a matrix) and <c>mpe-cmyk.icc</c> (DToB1: a curve set, a four-input 5-point CLUT of float32Number values, a matrix).
/// Conversion is a hot path: <c>Allocated</c> must read <c>-</c>; <c>Broadside.Rendering.Tests.Icc.IccAllocationTests</c> fails the
/// build if it does not.
/// </summary>
[MemoryDiagnoser]
public class IccMultiProcessConversionBenchmarks
{
    private const int Pixels = 1 << 20;

    private PdfDocument? _document;
    private PdfColorConverter? _converter;
    private byte[] _samples = [];
    private byte[] _bytes = [];

    /// <summary>The profile: <c>mpe-rgb.icc</c> or <c>mpe-cmyk.icc</c>.</summary>
    [Params("mpe-rgb.icc", "mpe-cmyk.icc")]
    public string Profile { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        byte[] profile = File.ReadAllBytes(Path.Combine(CorpusLocator.RepositoryRoot, "tests", "Broadside.Fuzz", "Seeds", "icc-profile", Profile));
        int components = Profile == "mpe-cmyk.icc" ? 4 : 3;
        _document = PdfDocument.Create(new PdfOptions().UseIccColorManagement());
        var dictionary = new CosDictionary { [new CosName("N")] = new CosInteger(components) };
        CosArray space = [new CosName("ICCBased"), new CosStream(dictionary, profile)];
        _converter = _document.GetColorConverter(_document.GetColorSpace(space));
        if (_document.Diagnostics.Count > 0 || _converter.InputCount != components)
        {
            throw new InvalidOperationException($"{Profile} does not read cleanly.");
        }

        // Deterministic pseudo-random samples (a multiplicative hash), so every run converts the same data.
        _samples = new byte[Pixels * components];
        for (int i = 0; i < _samples.Length; i++)
        {
            _samples[i] = (byte)(unchecked((uint)i * 2654435761u) >> 24);
        }

        _bytes = new byte[Pixels * 3];
    }

    [GlobalCleanup]
    public void Cleanup() => _document?.Dispose();

    /// <summary>A megapixel of 8-bit samples to 8-bit RGB.</summary>
    [Benchmark]
    public int ConvertBytes()
    {
        _converter!.Convert(_samples, _bytes, Pixels);
        return _bytes[^1];
    }
}
