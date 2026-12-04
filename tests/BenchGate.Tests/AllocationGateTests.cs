namespace Broadside.Tools.BenchGate.Tests;

/// <summary>Allocations are compared with the stored baseline and must match it exactly, in either direction.</summary>
public sealed class AllocationGateTests
{
    [Fact]
    public void Allocations_equal_to_the_baseline_pass()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.True(report.Passed);
        Assert.Empty(report.Failures);
    }

    [Fact]
    public void An_allocation_the_baseline_does_not_have_fails()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 24, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.False(report.Passed);
        GateFinding finding = Assert.Single(report.Failures);
        Assert.Equal(ResultsTree.Lexer, finding.Benchmark);
        Assert.Equal(FindingKind.AllocationChanged, finding.Kind);
        Assert.Equal("allocates 24 B per call; the baseline is 0 B", finding.Message);
    }

    [Fact]
    public void An_allocation_only_run_fails_on_a_changed_figure_and_on_a_case_no_shard_ran()
    {
        // Every pull request's `allocations` jobs (issue #389): head figures only, no base commit and no timing rounds.
        using var tree = new ResultsTree();
        tree.AddAllocation("bench-gate-allocations-0/alloc-0/allocations/head", "allocations", ResultsTree.Lexer, 24);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0), (ResultsTree.Flate, 16));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.False(report.Passed);
        Assert.Equal(
            [(ResultsTree.Lexer, FindingKind.AllocationChanged), (ResultsTree.Flate, FindingKind.NotRun)],
            report.Failures.Select(static finding => (finding.Benchmark, finding.Kind)).OrderBy(static pair => pair.Kind));
    }

    [Fact]
    public void Split_jobs_combine_the_allocation_figures_with_the_timing_rounds()
    {
        // The `measure` jobs (bench/run-gate.sh --measure times) write the rounds and the base commit's figures; the pull
        // request's figures come from the `allocations` jobs' artifacts.
        using var tree = new ResultsTree();
        tree.Add("bench-gate-shard-0/shard-0/round-1/base", ResultsTree.Lexer, 8, ResultsTree.Around(1000))
            .Add("bench-gate-shard-0/shard-0/round-1/head", ResultsTree.Lexer, 8, ResultsTree.Around(1000));
        string headFigures = Path.Combine(tree.Root, "bench-gate-shard-0", "shard-0", "allocations", "head");
        Directory.Delete(headFigures, recursive: true);
        tree.AddAllocation("bench-gate-allocations-0/alloc-0/allocations/head", "allocations", ResultsTree.Lexer, 0);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.True(report.Passed);
        Assert.Single(report.Times);
        GateFinding stale = Assert.Single(report.Findings);
        Assert.Equal(FindingKind.BaselineStale, stale.Kind);
    }

    [Fact]
    public void Fewer_allocations_than_the_baseline_also_fail_until_the_baseline_is_updated()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 64, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 64));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        GateFinding finding = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.AllocationChanged, finding.Kind);
        Assert.Equal("allocates 0 B per call; the baseline is 64 B", finding.Message);
    }

    [Fact]
    public void A_benchmark_missing_from_the_baseline_fails()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Flate, 0, ResultsTree.Around(500));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        GateFinding finding = Assert.Single(report.Failures);
        Assert.Equal(ResultsTree.Flate, finding.Benchmark);
        Assert.Equal(FindingKind.NotInBaseline, finding.Kind);
    }

    [Fact]
    public void A_baseline_benchmark_that_no_longer_runs_fails()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0), (ResultsTree.Flate, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        GateFinding finding = Assert.Single(report.Failures);
        Assert.Equal(ResultsTree.Flate, finding.Benchmark);
        Assert.Equal(FindingKind.NotRun, finding.Kind);
    }

    [Fact]
    public void Recording_writes_a_baseline_that_the_same_results_pass()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Flate, 112, ResultsTree.Around(500));
        string recorded = Path.Combine(tree.Root, "recorded.json");

        BenchmarkGate.Record(tree.Root, recorded);
        GateReport report = BenchmarkGate.Run(recorded, tree.Root);

        Assert.True(report.Passed);
        Assert.Equal(
            """
            {
              "Benchmarks": {
                "Broadside.Benchmarks.FlateBenchmarks.Decode": 112,
                "Broadside.Benchmarks.LexerBenchmarks.Tokenize(File: \"empty-page.pdf\")": 0
              }
            }

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(recorded));
    }

    [Fact]
    public void A_case_that_ran_without_an_allocation_figure_fails()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("head", 1, ResultsTree.Lexer, 0, ResultsTree.Around(1000))
            .Add("round-1/head", ResultsTree.Flate, 0, ResultsTree.Around(500));
        File.Delete(Path.Combine(tree.Root, "allocations", "head", "round-1.json"));
        tree.AddAllocation("allocations/head", "round-1", ResultsTree.Lexer, 0);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0), (ResultsTree.Flate, 0));

        GateFinding finding = Assert.Single(BenchmarkGate.Run(baseline, tree.Root).Failures);

        Assert.Equal(ResultsTree.Flate, finding.Benchmark);
        Assert.Equal(FindingKind.NoAllocationFigure, finding.Kind);
    }

    [Fact]
    public void A_range_in_the_baseline_file_is_refused()
    {
        using var tree = new ResultsTree();
        string ranged = tree.WriteBaselineText(
            """{ "Benchmarks": { "Broadside.Benchmarks.LexerBenchmarks.Tokenize(File: \"empty-page.pdf\")": { "Min": 6800000, "Max": 6820000 } } }""");

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => AllocationBaseline.Load(ranged));

        Assert.Contains("must be a whole number of bytes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Figures_that_differ_between_processes_fail_even_when_one_matches_the_baseline()
    {
        using var tree = new ResultsTree();
        tree.Add("round-1/head", ResultsTree.Lexer, 1000, ResultsTree.Around(1000))
            .Add("round-2/head", ResultsTree.Lexer, 1040, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 1000));

        GateFinding finding = Assert.Single(BenchmarkGate.Run(baseline, tree.Root).Failures);

        Assert.Equal(FindingKind.AllocationChanged, finding.Kind);
        Assert.Contains("varies between processes", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Recording_writes_one_exact_figure_per_case()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("head", 2, ResultsTree.Lexer, 1000, ResultsTree.Around(1000));

        AllocationBaseline recorded = BenchmarkGate.Record(tree.Root, Path.Combine(tree.Root, "recorded.json"));

        Assert.Equal(1000, recorded.Allocations[ResultsTree.Lexer]);
        Assert.Contains("\"Broadside.Benchmarks.LexerBenchmarks.Tokenize(File: \\\"empty-page.pdf\\\")\": 1000", File.ReadAllText(Path.Combine(tree.Root, "recorded.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_base_commit_that_already_differs_from_the_baseline_is_a_stale_baseline_notice()
    {
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Lexer, 32, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Lexer, 0, ResultsTree.Around(1000));
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.True(report.Passed);
        Assert.Equal(FindingKind.BaselineStale, Assert.Single(report.Findings).Kind);
    }

    [Fact]
    public void A_case_that_opted_out_of_the_allocation_gate_needs_no_figure_and_still_has_its_time_compared()
    {
        // `[BenchmarkCategory("no-allocation-gate")]`: --gate-allocations lists the case under NotGated and writes no figure; the
        // timing rounds still run it. It is neither "no figure" nor "not in the baseline", and a slowdown still fails.
        using var tree = new ResultsTree();
        tree.AddRounds("base", 2, ResultsTree.Flate, 8, ResultsTree.Around(1000))
            .AddRounds("head", 2, ResultsTree.Flate, 99, ResultsTree.Around(1300));
        foreach (string file in Directory.EnumerateFiles(tree.Root, "*.json", SearchOption.AllDirectories).Where(static file => file.Contains("allocations", StringComparison.Ordinal)))
        {
            File.Delete(file);
        }

        foreach (string side in new[] { "base", "head" })
        {
            tree.AddNotGated($"allocations/{side}", "allocations", ResultsTree.Flate);
        }

        string baseline = tree.WriteBaseline();

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        GateFinding finding = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.Slower, finding.Kind);
        Assert.Equal(ResultsTree.Flate, finding.Benchmark);
    }

    [Fact]
    public void An_opted_out_case_is_not_reported_missing_when_a_shard_only_lists_it()
    {
        using var tree = new ResultsTree();
        tree.AddNotGated("shard-0/allocations/head", "allocations", ResultsTree.Flate)
            .AddAllocation("shard-0/allocations/head", "allocations", ResultsTree.Lexer, 0);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0), (ResultsTree.Flate, 16));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.True(report.Passed);
        Assert.Empty(report.Failures);
    }

    [Fact]
    public void A_new_corpus_case_is_a_notice_with_its_baseline_line_not_a_failure()
    {
        // `[BenchmarkCategory("corpus-case")]` (OpenAndWalk, one case per corpus file, issue #839): a corpus file added since the
        // baseline was recorded has no entry yet. Every pull request that added one used to fail the gate once.
        const string newFile = "Broadside.Benchmarks.OpenAndWalkBenchmarks.OpenAndWalk(File: \"new-file.pdf\")";
        using var tree = new ResultsTree();
        tree.AddAllocation("shard-0/allocations/head", "allocations", ResultsTree.Lexer, 0)
            .AddAllocation("shard-0/allocations/head", "allocations", newFile, 4096)
            .AddCorpusCase("shard-0/allocations/head", "allocations", newFile);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 0));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.True(report.Passed);
        GateFinding finding = Assert.Single(report.Findings);
        Assert.Equal(FindingKind.NewCorpusCase, finding.Kind);
        Assert.Equal(4096, finding.Measured);
        Assert.Contains("+    \"Broadside.Benchmarks.OpenAndWalkBenchmarks.OpenAndWalk(File: \\\"new-file.pdf\\\")\": 4096,", report.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_recorded_corpus_case_is_compared_exactly()
    {
        const string file = "Broadside.Benchmarks.OpenAndWalkBenchmarks.OpenAndWalk(File: \"empty-page.pdf\")";
        using var tree = new ResultsTree();
        tree.AddAllocation("shard-0/allocations/head", "allocations", file, 4104)
            .AddCorpusCase("shard-0/allocations/head", "allocations", file);
        string baseline = tree.WriteBaseline((file, 4096));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root);

        Assert.Equal(FindingKind.AllocationChanged, Assert.Single(report.Failures).Kind);
    }

    [Fact]
    public void An_accepting_run_reports_allocation_changes_as_notices_with_their_baseline_lines()
    {
        // The accept-baselines label (issue #839): changed, new and removed cases are accepted; the re-recorded baseline carries them.
        using var tree = new ResultsTree();
        tree.AddAllocation("shard-0/allocations/head", "allocations", ResultsTree.Lexer, 72)
            .AddAllocation("shard-0/allocations/head", "allocations", ResultsTree.Flate, 16);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 64), ("Broadside.Benchmarks.Gone.Method", 8));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root, GateOptions.Default with { AcceptAllocations = true });

        Assert.True(report.Passed);
        Assert.Equal(3, report.Findings.Count);
        Assert.All(report.Findings, static finding => Assert.Equal(FindingKind.AllocationAccepted, finding.Kind));
        Assert.Contains("Baseline update", report.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_accepting_run_still_fails_a_figure_that_varies_between_processes()
    {
        using var tree = new ResultsTree();
        tree.AddAllocation("shard-0/allocations/head", "allocations", ResultsTree.Lexer, 64)
            .AddAllocation("shard-1/allocations/head", "allocations", ResultsTree.Lexer, 72);
        string baseline = tree.WriteBaseline((ResultsTree.Lexer, 64));

        GateReport report = BenchmarkGate.Run(baseline, tree.Root, GateOptions.Default with { AcceptAllocations = true });

        Assert.Equal(FindingKind.AllocationChanged, Assert.Single(report.Failures).Kind);
    }
}
