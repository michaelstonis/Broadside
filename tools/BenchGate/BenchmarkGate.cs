using System.Globalization;

namespace Broadside.Tools.BenchGate;

/// <summary>
/// The benchmark regression gate (spec story 52, issue #139). Allocations of the pull request are compared with the stored
/// baseline and must match exactly. Times are compared with the base commit measured on the same runner in the same job,
/// never with stored times: shared CI runners differ in CPU model and load from job to job by more than the regressions the
/// gate looks for, while two builds measured side by side on one runner differ by little. See <see cref="GateOptions"/>.
/// </summary>
public static class BenchmarkGate
{
    /// <summary>Compares the results under <paramref name="resultsRoot"/> with the baseline file at <paramref name="baselinePath"/>.</summary>
    public static GateReport Run(string baselinePath, string resultsRoot, GateOptions? options = null)
    {
        options ??= GateOptions.Default;
        AllocationBaseline baseline = AllocationBaseline.Load(baselinePath);
        GateResults results = GateResults.Load(resultsRoot);
        IReadOnlyCollection<string> head = results.HeadCaseNames();

        var findings = new List<GateFinding>();
        CompareAllocations(baseline, results, head, options, findings);
        List<TimeComparison> times = CompareTimes(results, options, findings);

        GateFinding[] ordered = [.. findings
            .OrderBy(static finding => finding.IsFailure ? 0 : 1)
            .ThenBy(static finding => finding.Kind)
            .ThenBy(static finding => finding.Pass)
            .ThenBy(static finding => finding.Benchmark, StringComparer.Ordinal)];
        Dictionary<TimePass, int> roundCounts = results.Timings.ToDictionary(static timing => timing.Key, static timing => timing.Value.Rounds.Count);
        return new GateReport(ordered, times, head.Count, roundCounts, results.Machines, baselinePath.Replace('\\', '/'));
    }

    /// <summary>
    /// The full names of the cases the rounds alone find slower, for the confirmation pass (BenchmarkDotNet's <c>--filter</c>
    /// matches a full name with its parameters). Empty when nothing is slower.
    /// </summary>
    public static IReadOnlyList<string> Suspects(string resultsRoot, GateOptions? options = null)
    {
        options ??= GateOptions.Default;
        GateResults results = GateResults.Load(resultsRoot);
        var filters = new SortedSet<string>(StringComparer.Ordinal);
        foreach (((_, string name), Sample sample) in Samples(results))
        {
            if (sample.IsSlower(options))
            {
                filters.Add(name);
            }
        }

        return [.. filters];
    }

    /// <summary>
    /// The methods (<c>Namespace.Type.Method</c>, as <c>--list flat</c> prints them) that shard <paramref name="index"/> of
    /// <paramref name="count"/> runs: each method weighs its number of cases in <paramref name="baseline"/> (at least 1), and the
    /// heaviest methods are dealt first, each to the lightest shard, so the shards take about the same time. A method in
    /// <paramref name="split"/> splits its own cases over the shards (the benchmark reads <c>BROADSIDE_BENCH_PARTITION</c>), so it
    /// goes to every shard with an equal share of its weight. Sorted by name.
    /// </summary>
    public static IReadOnlyList<string> Shard(IEnumerable<string> methods, AllocationBaseline baseline, int count, int index, IReadOnlyCollection<string>? split = null)
    {
        split ??= [];
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);

        var weights = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in baseline.Allocations.Keys)
        {
            int parenthesis = name.IndexOf('(', StringComparison.Ordinal);
            string method = parenthesis < 0 ? name : name[..parenthesis];
            weights[method] = weights.GetValueOrDefault(method) + 1;
        }

        string[] listed = [.. methods.Select(static line => line.Trim()).Where(static line => line.Length > 0).Distinct(StringComparer.Ordinal)];
        var loads = new double[count];
        var assigned = new List<string>();
        foreach (string method in listed.Where(split.Contains))
        {
            for (int shard = 0; shard < count; shard++)
            {
                loads[shard] += Math.Max(1, weights.GetValueOrDefault(method)) / (double)count;
            }

            assigned.Add(method);
        }

        foreach (string method in listed
            .Where(method => !split.Contains(method))
            .OrderByDescending(method => Math.Max(1, weights.GetValueOrDefault(method)))
            .ThenBy(static method => method, StringComparer.Ordinal))
        {
            int lightest = Array.IndexOf(loads, loads.Min());
            loads[lightest] += Math.Max(1, weights.GetValueOrDefault(method));
            if (lightest == index)
            {
                assigned.Add(method);
            }
        }

        return [.. assigned.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Writes the pull request side's allocations under <paramref name="resultsRoot"/> as a baseline file
    /// (<see cref="AllocationBaseline.From"/>).
    /// </summary>
    public static AllocationBaseline Record(string resultsRoot, string outputPath)
    {
        GateResults results = GateResults.Load(resultsRoot);
        AllocationBaseline baseline = AllocationBaseline.From(results.Allocations.Head);
        baseline.Save(outputPath);
        return baseline;
    }

    private static void CompareAllocations(
        AllocationBaseline baseline,
        GateResults results,
        IReadOnlyCollection<string> head,
        GateOptions options,
        List<GateFinding> findings)
    {
        foreach (string name in head)
        {
            if (results.Allocations.NotGated.Contains(name))
            {
                continue;
            }

            if (!results.Allocations.Head.TryGetValue(name, out List<long>? values) || values.Count == 0)
            {
                findings.Add(new GateFinding(name, FindingKind.NoAllocationFigure, "ran, but the allocation measurement (--gate-allocations) has no figure for it; see the measure job's log"));
                continue;
            }

            long[] measured = [.. values.Distinct().Order()];
            if (!baseline.Allocations.TryGetValue(name, out long expected))
            {
                if (results.Allocations.CorpusCases.Contains(name))
                {
                    findings.Add(new GateFinding(name, FindingKind.NewCorpusCase, Invariant($"a corpus file added since the baseline was recorded: allocates {Bytes(measured)} per call; recorded with the next baseline update"), Measured: measured[^1]));
                    continue;
                }

                findings.Add(Accepted(options, new GateFinding(name, FindingKind.NotInBaseline, Invariant($"allocates {Bytes(measured)} per call and has no baseline entry"), Measured: measured[^1])));
                continue;
            }

            if (measured.Length != 1 || measured[0] != expected)
            {
                string varies = measured.Length > 1 ? " (it varies between processes: make it deterministic, see #288)" : string.Empty;
                var changed = new GateFinding(name, FindingKind.AllocationChanged, Invariant($"allocates {Bytes(measured)} per call{varies}; the baseline is {expected} B"), expected, measured[^1]);
                findings.Add(measured.Length == 1 ? Accepted(options, changed) : changed);
                continue;
            }

            if (results.Allocations.Base.TryGetValue(name, out List<long>? onBase) && onBase.Any(bytes => bytes != expected))
            {
                long[] stale = [.. onBase.Distinct().Order()];
                findings.Add(new GateFinding(name, FindingKind.BaselineStale, Invariant($"the base commit allocates {Bytes(stale)} per call, not the baseline's {expected} B")));
            }
        }

        foreach ((string name, long expected) in baseline.Allocations)
        {
            if (!options.Subset && !head.Contains(name) && !results.Allocations.NotGated.Contains(name))
            {
                findings.Add(Accepted(options, new GateFinding(name, FindingKind.NotRun, "is in the baseline but did not run", expected)));
            }
        }
    }

    /// <summary>The finding as an accepted change when the run accepts its allocation figures (<see cref="GateOptions.AcceptAllocations"/>).</summary>
    private static GateFinding Accepted(GateOptions options, GateFinding finding) =>
        options.AcceptAllocations ? finding with { Kind = FindingKind.AllocationAccepted, Message = finding.Message + " (accepted)" } : finding;

    private static List<TimeComparison> CompareTimes(GateResults results, GateOptions options, List<GateFinding> findings)
    {
        var times = new List<TimeComparison>();
        foreach (((TimePass pass, string name), Sample sample) in Samples(results))
        {
            // Every rerun of the case must reproduce the slowdown: one rerun after the default pass's two rounds, two (in opposite
            // orders) after the single round of the AVX-512-off pass.
            var reruns = new List<double>();
            bool confirmed = true;
            foreach (GatePass rerun in results.Timings[pass].Confirmations.Values)
            {
                if (rerun.Base.TryGetValue(name, out BenchmarkCase? confirmBase)
                    && rerun.Head.TryGetValue(name, out BenchmarkCase? confirmHead)
                    && confirmBase.NanosecondsPerOperation.Count > 0
                    && confirmHead.NanosecondsPerOperation.Count > 0)
                {
                    // Issue #554: the same build runs some cases at two or three distinct speeds depending on the process (GrayToRgb
                    // at 101, 132 or 138 ns on the Xeon 6975P-C), so one process per commit can look 1.3x slower than itself. The
                    // rerun measures several processes per commit and compares the pull request's fastest with the base's
                    // slowest: a regression slows every process, a slow draw of identical code does not.
                    double headFastest = ProcessMedians(confirmHead).Min();
                    double baseSlowest = ProcessMedians(confirmBase).Max();
                    reruns.Add(headFastest / baseSlowest);
                    confirmed &= headFastest / baseSlowest >= options.RoundRatio && headFastest - baseSlowest >= options.MinimumDifferenceNanoseconds;
                }
            }

            MachineInfo? machine = sample.Runner is string runner && results.Machines.TryGetValue(runner, out MachineInfo? found) ? found : null;
            times.Add(new TimeComparison(name, sample.BaseMedian, sample.HeadMedian, sample.Ratio, sample.RoundRatios, reruns, pass, machine));
            string rerunText = reruns.Count switch
            {
                0 => string.Empty,
                1 => Invariant($"; rerun {reruns[0]:0.00}"),
                _ => "; reruns " + string.Join(", ", reruns.Select(static ratio => ratio.ToString("0.00", CultureInfo.InvariantCulture))),
            };
            string where = machine is null ? string.Empty : $" on {machine.Describe()}";
            string detail = Invariant(
                $"{sample.Ratio:0.00}x: {GateReport.FormatTime(sample.BaseMedian)} on base, {GateReport.FormatTime(sample.HeadMedian)} here (rounds {string.Join(", ", sample.RoundRatios.Select(static ratio => ratio.ToString("0.00", CultureInfo.InvariantCulture)))}{rerunText}){where}");

            if (sample.IsSlower(options) && confirmed)
            {
                findings.Add(new GateFinding(name, FindingKind.Slower, detail, Pass: pass));
            }
            else if (sample.Ratio >= options.NoticeRatio)
            {
                findings.Add(new GateFinding(name, FindingKind.SlowerWithinTolerance, detail, Pass: pass));
            }
            else if (sample.Ratio <= 1 / options.FailRatio)
            {
                findings.Add(new GateFinding(name, FindingKind.Faster, detail, Pass: pass));
            }
        }

        return times;
    }

    /// <summary>Every case that has measured iterations on both sides of at least one round, by timing pass and full name.</summary>
    private static SortedDictionary<(TimePass Pass, string Name), Sample> Samples(GateResults results)
    {
        var samples = new SortedDictionary<(TimePass Pass, string Name), Sample>(Comparer<(TimePass Pass, string Name)>.Create(
            static (x, y) => x.Pass != y.Pass ? x.Pass.CompareTo(y.Pass) : string.CompareOrdinal(x.Name, y.Name)));
        foreach ((TimePass timePass, TimingResults timing) in results.Timings)
        {
            var rounds = new SortedDictionary<string, List<(IReadOnlyList<double>, IReadOnlyList<double>)>>(StringComparer.Ordinal);
            var runners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (GatePass pass in timing.Rounds.Values)
            {
                foreach ((string name, BenchmarkCase head) in pass.Head)
                {
                    if (!pass.Base.TryGetValue(name, out BenchmarkCase? @base)
                        || head.NanosecondsPerOperation.Count == 0
                        || @base.NanosecondsPerOperation.Count == 0)
                    {
                        continue;
                    }

                    if (!rounds.TryGetValue(name, out List<(IReadOnlyList<double>, IReadOnlyList<double>)>? list))
                    {
                        rounds[name] = list = [];
                    }

                    list.Add((@base.NanosecondsPerOperation, head.NanosecondsPerOperation));
                    if (pass.Runners.TryGetValue(name, out string? runner))
                    {
                        runners.TryAdd(name, runner);
                    }
                }
            }

            foreach ((string name, List<(IReadOnlyList<double>, IReadOnlyList<double>)> list) in rounds)
            {
                samples[(timePass, name)] = new Sample(list, runners.GetValueOrDefault(name));
            }
        }

        return samples;
    }

    /// <summary>The median of each measuring process's iterations of a case; processes that measured nothing are skipped.</summary>
    private static IEnumerable<double> ProcessMedians(BenchmarkCase benchmark) => benchmark.Processes
        .Where(static process => process.Count > 0)
        .Select(static process => Sample.Quantile([.. process.Order()], 0.5));

    private static string Bytes(long[] values) => values.Length == 1
        ? Invariant($"{values[0]} B")
        : Invariant($"{values[0]} B to {values[^1]} B (it varies between runs)");

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>One case's iterations over the rounds, base and pull request.</summary>
    private sealed class Sample
    {
        private readonly double[] _base;
        private readonly double[] _head;

        public Sample(IReadOnlyList<(IReadOnlyList<double> Base, IReadOnlyList<double> Head)> rounds, string? runner)
        {
            Runner = runner;
            _base = [.. rounds.SelectMany(static round => round.Base).Order()];
            _head = [.. rounds.SelectMany(static round => round.Head).Order()];
            BaseMedian = Quantile(_base, 0.5);
            HeadMedian = Quantile(_head, 0.5);
            RoundRatios = [.. rounds.Select(static round => Quantile([.. round.Head.Order()], 0.5) / Quantile([.. round.Base.Order()], 0.5))];
        }

        /// <summary>The results folder the pull request's iterations came from (the first round's), when known.</summary>
        public string? Runner { get; }

        public double BaseMedian { get; }

        public double HeadMedian { get; }

        public double Ratio => HeadMedian / BaseMedian;

        public double Difference => HeadMedian - BaseMedian;

        public IReadOnlyList<double> RoundRatios { get; }

        public bool IsSlower(GateOptions options) =>
            Ratio >= options.FailRatio
            && Difference >= options.MinimumDifferenceNanoseconds
            && RoundRatios.All(ratio => ratio >= options.RoundRatio)
            && Quantile(_head, 0.25) > Quantile(_base, 0.75);

        /// <summary>Linear interpolation between closest ranks of a sorted sample.</summary>
        public static double Quantile(double[] sorted, double p)
        {
            if (sorted.Length == 1)
            {
                return sorted[0];
            }

            double position = p * (sorted.Length - 1);
            int lower = (int)Math.Floor(position);
            int upper = Math.Min(lower + 1, sorted.Length - 1);
            return sorted[lower] + ((sorted[upper] - sorted[lower]) * (position - lower));
        }
    }
}
