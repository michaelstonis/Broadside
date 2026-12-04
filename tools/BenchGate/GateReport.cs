using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Broadside.Tools.BenchGate;

/// <summary>What a finding is about.</summary>
public enum FindingKind
{
    /// <summary>Bytes allocated per operation differ from the stored baseline (more or fewer). Fails the gate.</summary>
    AllocationChanged,

    /// <summary>The case ran but has no baseline entry (a new or renamed benchmark). Fails the gate.</summary>
    NotInBaseline,

    /// <summary>The baseline has the case but the run did not produce it (a removed or renamed benchmark, or a failed run). Fails the gate.</summary>
    NotRun,

    /// <summary>The run has no allocation figure for the case (no <c>[MemoryDiagnoser]</c>). Fails the gate.</summary>
    NoAllocationFigure,

    /// <summary>Measurably slower than the base commit under every condition of <see cref="GateOptions"/>. Fails the gate.</summary>
    Slower,

    /// <summary>Slower than the notice ratio but not failing (one condition of <see cref="GateOptions"/> did not hold). A notice.</summary>
    SlowerWithinTolerance,

    /// <summary>The base commit's allocation already differs from the baseline: the baseline is stale. A notice.</summary>
    BaselineStale,

    /// <summary>Faster than the base commit by the fail ratio or more. A notice.</summary>
    Faster,

    /// <summary>
    /// A case of a corpus-case method (one case per corpus file) with no baseline entry: a corpus file added since the baseline was
    /// recorded. A notice; the case is compared exactly once it is recorded.
    /// </summary>
    NewCorpusCase,

    /// <summary>
    /// A changed, new or no longer run allocation case in a run that accepts its figures (<see cref="GateOptions.AcceptAllocations"/>,
    /// the <c>accept-baselines</c> label). A notice; the re-recorded baseline carries its line.
    /// </summary>
    AllocationAccepted,
}

/// <summary>One finding about one benchmark case.</summary>
/// <param name="Benchmark">The case's full name.</param>
/// <param name="Kind">What it is about.</param>
/// <param name="Message">One line for people.</param>
/// <param name="Baseline">The baseline's bytes per operation, for allocation findings that have one.</param>
/// <param name="Measured">The measured bytes per operation (the largest when runs disagree), for allocation findings that have one.</param>
/// <param name="Pass">The timing pass a time finding comes from; null for allocation findings.</param>
public sealed record GateFinding(string Benchmark, FindingKind Kind, string Message, long? Baseline = null, long? Measured = null, TimePass? Pass = null)
{
    /// <summary>True when the finding fails the gate.</summary>
    public bool IsFailure => Kind is FindingKind.AllocationChanged or FindingKind.NotInBaseline or FindingKind.NotRun
        or FindingKind.NoAllocationFigure or FindingKind.Slower;

    /// <summary>The finding's kind in words, naming the AVX-512-off pass (issue #539) for its time findings.</summary>
    public string Label => (Kind switch
    {
        FindingKind.AllocationChanged => "allocation changed",
        FindingKind.NotInBaseline => "not in the baseline",
        FindingKind.NotRun => "did not run",
        FindingKind.NoAllocationFigure => "no allocation figure",
        FindingKind.Slower => "slower",
        FindingKind.SlowerWithinTolerance => "slower, within tolerance",
        FindingKind.BaselineStale => "baseline stale",
        FindingKind.Faster => "faster",
        FindingKind.NewCorpusCase => "new corpus case",
        FindingKind.AllocationAccepted => "allocation change accepted",
        _ => Kind.ToString(),
    }) + (Pass == TimePass.Avx512Off ? " with AVX-512 disabled" : string.Empty);
}

/// <summary>One case's time comparison, for the full table in the summary.</summary>
/// <param name="Benchmark">The case's full name.</param>
/// <param name="BaseMedian">Median of the base commit's iterations, ns per operation.</param>
/// <param name="HeadMedian">Median of the pull request's iterations, ns per operation.</param>
/// <param name="Ratio">Head over base.</param>
/// <param name="RoundRatios">The same ratio per round.</param>
/// <param name="ConfirmationRatios">The ratio of each rerun, when the case was rerun.</param>
/// <param name="Pass">The timing pass: the runner's default instruction sets, or AVX-512 disabled.</param>
/// <param name="Machine">The runner that measured the case, when its <c>machine.json</c> was found.</param>
public sealed record TimeComparison(
    string Benchmark,
    double BaseMedian,
    double HeadMedian,
    double Ratio,
    IReadOnlyList<double> RoundRatios,
    IReadOnlyList<double> ConfirmationRatios,
    TimePass Pass = TimePass.Default,
    MachineInfo? Machine = null);

/// <summary>The gate's verdict and its job summary.</summary>
public sealed class GateReport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal GateReport(
        IReadOnlyList<GateFinding> findings,
        IReadOnlyList<TimeComparison> times,
        int caseCount,
        IReadOnlyDictionary<TimePass, int> roundCounts,
        IReadOnlyDictionary<string, MachineInfo> machines,
        string baselinePath)
    {
        Findings = findings;
        Times = times;
        CaseCount = caseCount;
        RoundCounts = roundCounts;
        Machines = machines;
        BaselinePath = baselinePath;
    }

    /// <summary>Every finding, failures first.</summary>
    public IReadOnlyList<GateFinding> Findings { get; }

    /// <summary>The findings that fail the gate.</summary>
    public IReadOnlyList<GateFinding> Failures => [.. Findings.Where(static finding => finding.IsFailure)];

    /// <summary>Every case compared in time, in name order.</summary>
    public IReadOnlyList<TimeComparison> Times { get; }

    /// <summary>Cases the pull request side ran.</summary>
    public int CaseCount { get; }

    /// <summary>Interleaved rounds read in the default pass.</summary>
    public int RoundCount => RoundCounts.GetValueOrDefault(TimePass.Default);

    /// <summary>Interleaved rounds read, by timing pass.</summary>
    public IReadOnlyDictionary<TimePass, int> RoundCounts { get; }

    /// <summary>The machines the jobs measured on, by results folder (issue #539).</summary>
    public IReadOnlyDictionary<string, MachineInfo> Machines { get; }

    /// <summary>The baseline file compared against.</summary>
    public string BaselinePath { get; }

    /// <summary>True when nothing fails.</summary>
    public bool Passed => !Findings.Any(static finding => finding.IsFailure);

    /// <summary>The GitHub job summary: verdict, one row per failure, notices, the full time table folded, and how to update the baseline.</summary>
    public string ToMarkdown(string? baseName = null)
    {
        var text = new StringBuilder();
        IReadOnlyList<GateFinding> failures = Failures;
        string against = baseName is null ? "the base commit" : $"the base commit `{baseName}`";

        // An allocation-only run (every pull request outside the hot paths, issue #389) reads no timing rounds.
        int offRounds = RoundCounts.GetValueOrDefault(TimePass.Avx512Off);
        string times = RoundCount == 0 && offRounds == 0
            ? "times were not compared in this run (they are on hot-path and `perf`-labelled pull requests, pull requests into `main` and nightly; `bench/baselines/gate/README.md`, \"When it runs\")."
            : Invariant($"times with {against}, run on the same runner in {RoundCount} interleaved round(s), slower cases rerun once to confirm")
                + (offRounds == 0
                    ? "."
                    : Invariant($"; and again with AVX-512 disabled in {offRounds} round(s), slower cases rerun twice, so a register-pressure regression shows whatever processor the runners have."));
        text.AppendLine("## Benchmark gate").AppendLine();
        text.AppendLine(Invariant(
            $"{(Passed ? "**Passed**" : $"**Failed**: {failures.Count} regression(s)")} over {CaseCount} benchmark case(s). Allocations (bytes per call) are compared with `{BaselinePath}`, exactly; {times}"));
        text.AppendLine();

        if (failures.Count > 0)
        {
            AppendTable(text, failures);
        }

        GateFinding[] notices = [.. Findings.Where(static finding => !finding.IsFailure)];
        if (notices.Length > 0)
        {
            text.AppendLine("### Notices").AppendLine();
            AppendTable(text, notices);
        }

        if (Machines.Count > 0)
        {
            AppendMachines(text);
        }

        if (Times.Count > 0)
        {
            text.AppendLine(Invariant($"<details><summary>All {Times.Count} time comparisons</summary>")).AppendLine();
            text.AppendLine("| Benchmark | Pass | Base | Pull request | Ratio | Rounds | Confirmation |");
            text.AppendLine("|---|---|---:|---:|---:|---|---:|");
            foreach (TimeComparison time in Times)
            {
                text.AppendLine(Invariant(
                    $"| {Code(time.Benchmark)} | {PassName(time.Pass, time.Machine)} | {FormatTime(time.BaseMedian)} | {FormatTime(time.HeadMedian)} | {time.Ratio:0.000} | {Ratios(time.RoundRatios)} | {Ratios(time.ConfirmationRatios)} |"));
            }

            text.AppendLine().AppendLine("</details>").AppendLine();
        }

        GateFinding[] baselineChanges = [.. failures.Where(static finding => finding.Kind is FindingKind.AllocationChanged or FindingKind.NotInBaseline or FindingKind.NotRun)
            .Concat(Findings.Where(static finding => finding.Kind is FindingKind.NewCorpusCase or FindingKind.AllocationAccepted))];
        if (baselineChanges.Length > 0)
        {
            text.AppendLine("### Baseline update").AppendLine();
            text.AppendLine(Invariant($"If these changes are intended, apply them to `{BaselinePath}`, or replace it with the `bench-gate-baseline` artifact of this run (the whole file re-recorded):"));
            text.AppendLine().AppendLine("```diff");
            foreach (GateFinding finding in baselineChanges)
            {
                string key = JsonSerializer.Serialize(finding.Benchmark, JsonOptions);
                if (finding.Baseline is long before)
                {
                    text.AppendLine(Invariant($"-    {key}: {before},"));
                }

                if (finding.Measured is long after)
                {
                    text.AppendLine(Invariant($"+    {key}: {after},"));
                }
            }

            text.AppendLine("```").AppendLine();
        }

        if (!Passed)
        {
            text.AppendLine("An allocation change or a new, renamed or removed benchmark that is intended is accepted by recording the baseline in this pull request; a slowdown that is intended needs the owner's review. Both procedures are in `bench/baselines/gate/README.md`.");
        }

        return text.ToString();
    }

    /// <summary>Formats nanoseconds with the unit BenchmarkDotNet would choose.</summary>
    public static string FormatTime(double nanoseconds) => nanoseconds switch
    {
        >= 1_000_000_000 => Invariant($"{nanoseconds / 1_000_000_000:0.000} s"),
        >= 1_000_000 => Invariant($"{nanoseconds / 1_000_000:0.000} ms"),
        >= 1_000 => Invariant($"{nanoseconds / 1_000:0.000} us"),
        _ => Invariant($"{nanoseconds:0.00} ns"),
    };

    private static void AppendTable(StringBuilder text, IEnumerable<GateFinding> findings)
    {
        text.AppendLine("| Benchmark | Finding | Detail |");
        text.AppendLine("|---|---|---|");
        foreach (GateFinding finding in findings)
        {
            text.AppendLine(Invariant($"| {Code(finding.Benchmark)} | {finding.Label} | {finding.Message.Replace("|", "\\|", StringComparison.Ordinal)} |"));
        }

        text.AppendLine();
    }

    /// <summary>The runners table: every job's processor and what its timings used of AVX-512 (issue #539).</summary>
    private void AppendMachines(StringBuilder text)
    {
        text.AppendLine(Invariant($"<details><summary>Runners: {Machines.Count} job(s), {Machines.Values.Count(static machine => machine.Avx512Hardware == true)} with AVX-512</summary>")).AppendLine();
        text.AppendLine("| Results | Processor | AVX-512 in the processor | Timings ran with |");
        text.AppendLine("|---|---|---|---|");
        foreach ((string folder, MachineInfo machine) in Machines)
        {
            string hardware = machine.Avx512Hardware switch { true => "yes", false => "no", null => "unknown" };
            text.AppendLine($"| `{folder}` | {machine.Cpu.Replace("|", "\\|", StringComparison.Ordinal)} | {hardware} | {machine.Avx512State()} |");
        }

        text.AppendLine().AppendLine("</details>").AppendLine();
    }

    private static string PassName(TimePass pass, MachineInfo? machine) => pass == TimePass.Avx512Off
        ? "AVX-512 off"
        : machine is null ? "default" : machine.Avx512Runtime ? "AVX-512 on" : "no AVX-512";

    private static string Ratios(IReadOnlyList<double> ratios) =>
        string.Join(", ", ratios.Select(static ratio => ratio.ToString("0.000", CultureInfo.InvariantCulture)));

    private static string Code(string name)
    {
        const string prefix = "Broadside.Benchmarks.";
        string shortName = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
        return "`" + shortName.Replace("|", "\\|", StringComparison.Ordinal) + "`";
    }

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
