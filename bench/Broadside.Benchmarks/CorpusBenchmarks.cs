using BenchmarkDotNet.Attributes;
using Broadside.TestSupport;

namespace Broadside.Benchmarks;

/// <summary>
/// Placeholder that exercises the harness end to end: locate the corpus, read every file. It is replaced by real
/// parser and renderer benchmarks as those land; keep <see cref="MemoryDiagnoserAttribute"/> on every benchmark class so
/// allocation regressions on hot paths are visible (see CLAUDE.md, "Code conventions").
/// </summary>
/// <remarks>
/// Out of the exact allocation comparison (<see cref="GateAllocations.NoAllocationGate"/>): it allocates every corpus file's bytes,
/// so its figure is the corpus's size and changed with every pull request that added a corpus file, which then failed the gate
/// once and conflicted with every other such pull request on the same baseline line (issue #839). Its time is still compared.
/// </remarks>
[MemoryDiagnoser]
public class CorpusBenchmarks
{
    private string[] _files = [];

    [GlobalSetup]
    public void Setup() => _files = CorpusLocator.CorpusFiles();

    [Benchmark]
    [BenchmarkCategory(GateAllocations.NoAllocationGate)]
    public long ReadAllCorpusFiles()
    {
        long total = 0;
        foreach (string file in _files)
        {
            total += File.ReadAllBytes(file).Length;
        }

        return total;
    }
}
