using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Parameters;
using BenchmarkDotNet.Running;

namespace Broadside.Benchmarks;

/// <summary>
/// The regression gate's allocation figures (<c>bench/baselines/gate/README.md</c>):
/// <c>--gate-allocations &lt;output.json&gt; --filter &lt;glob&gt;...</c> runs every matching benchmark case in this process, the way
/// BenchmarkDotNet would set it up (parameters, <c>[GlobalSetup]</c>, <c>[GlobalCleanup]</c>), warms it up, and records the fewest
/// bytes the current thread allocated in one call of the benchmark method over several calls. That is the steady-state cost of a
/// call, exactly and repeatably: BenchmarkDotNet's own <c>Allocated</c> divides one iteration's allocations, all threads included,
/// by an operation count its pilot chooses from timing, so a one-off cost per iteration (a cache rebuilt after its forced
/// collection, a background thread) shifts it by a varying amount, and the gate needs a figure that does not move.
/// This is the same measurement as <c>Broadside.TestSupport.Allocations.Measure</c> (issue #48), per benchmark case.
/// </summary>
internal static class GateAllocations
{
    /// <summary>The command-line switch that selects this mode.</summary>
    public const string Option = "--gate-allocations";

    /// <summary>
    /// The <c>[BenchmarkCategory]</c> that takes a case out of the exact allocation comparison (see "Cases whose allocations
    /// legitimately vary" in <c>bench/baselines/gate/README.md</c>). The case stays a normal benchmark and its time is still compared.
    /// </summary>
    public const string NoAllocationGate = "no-allocation-gate";

    /// <summary>
    /// The <c>[BenchmarkCategory]</c> of a method with one case per corpus file (see "Corpus cases" in
    /// <c>bench/baselines/gate/README.md</c>): a case it has with no baseline entry, a corpus file added since the baseline was
    /// recorded, is a notice instead of a failure. A case that has an entry is compared exactly, like any other.
    /// </summary>
    public const string CorpusCase = "corpus-case";

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int WarmUpCalls = 30;
    private const int MeasuredCalls = 10;

    /// <summary>
    /// The most a no-GC region is asked to hold: the generation-0 budget the gate runs this mode with (<c>DOTNET_GCgen0size</c>,
    /// 256 MB), so a case of up to about 21 MB a call is measured in one.
    /// </summary>
    private const long NoCollectionBudget = 256L << 20;
    private const long Slack = 1L << 20;
    private static readonly TimeSpan WarmUpBudget = TimeSpan.FromMilliseconds(500);

    /// <summary>Runs the mode; <paramref name="args"/> follow <see cref="Option"/>. Returns the process exit code.</summary>
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine($"usage: {Option} <output.json> [--filter <glob>...]");
            return 2;
        }

        string output = args[0];
        string[] patterns = args.Length > 2 && args[1] == "--filter" ? args[2..] : ["*"];
        var filter = new GlobFilter(patterns);

        var results = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var ungated = new SortedSet<string>(StringComparer.Ordinal);
        var corpusCases = new SortedSet<string>(StringComparer.Ordinal);
        int failures = 0;
        foreach (Type type in typeof(GateAllocations).Assembly.GetTypes()
            .Where(static type => type.IsPublic && !type.IsAbstract && type.GetMethods().Any(static method => method.GetCustomAttribute<BenchmarkAttribute>() is not null))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal))
        {
            foreach (BenchmarkCase benchmark in BenchmarkConverter.TypeToBenchmarks(type).BenchmarksCases.Where(filter.Predicate))
            {
                string name = FullNameProvider.GetBenchmarkName(benchmark);
                if (benchmark.Descriptor.Categories.Contains(NoAllocationGate, StringComparer.Ordinal))
                {
                    ungated.Add(name);
                    Console.WriteLine($"{"not gated",14}  {name}");
                    continue;
                }

                if (benchmark.Descriptor.Categories.Contains(CorpusCase, StringComparer.Ordinal))
                {
                    corpusCases.Add(name);
                }

                try
                {
                    results[name] = Measure(benchmark);
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{results[name],12} B  {name}"));
                }
                catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException or NotSupportedException)
                {
                    failures++;
                    Console.Error.WriteLine($"{name}: {(ex as TargetInvocationException)?.InnerException ?? ex}");
                }
            }
        }

        var benchmarks = new JsonObject();
        foreach ((string name, long bytes) in results)
        {
            benchmarks[name] = bytes;
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var document = new JsonObject { ["Unit"] = "bytes per call", ["Benchmarks"] = benchmarks };
        if (ungated.Count > 0)
        {
            document["NotGated"] = new JsonArray([.. ungated.Select(static name => (JsonNode?)JsonValue.Create(name))]);
        }

        if (corpusCases.Count > 0)
        {
            document["CorpusCases"] = new JsonArray([.. corpusCases.Select(static name => (JsonNode?)JsonValue.Create(name))]);
        }

        File.WriteAllText(output, document.ToJsonString(options));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{results.Count} case(s) measured, {ungated.Count} not gated, {failures} failed; written to {output}."));
        return failures == 0 ? 0 : 1;
    }

    private static long Measure(BenchmarkCase benchmark)
    {
        Descriptor descriptor = benchmark.Descriptor;
        MethodInfo workload = descriptor.WorkloadMethod;
        if (workload.GetParameters().Length > 0)
        {
            throw new NotSupportedException("benchmarks with [Arguments] are not supported by the allocation gate yet");
        }

        if (descriptor.IterationSetupMethod is not null || descriptor.IterationCleanupMethod is not null)
        {
            throw new NotSupportedException("benchmarks with [IterationSetup] or [IterationCleanup] are not supported by the allocation gate yet");
        }

        object instance = Activator.CreateInstance(descriptor.Type)
            ?? throw new InvalidOperationException($"cannot create {descriptor.Type}");
        foreach (ParameterInstance parameter in benchmark.Parameters.Items)
        {
            Set(descriptor.Type, parameter.IsStatic ? null : instance, parameter.Name, parameter.Value);
        }

        descriptor.GlobalSetupMethod?.Invoke(instance, null);
        try
        {
            Type returns = workload.ReturnType;
            MethodInfo measure = returns == typeof(void)
                ? typeof(GateAllocations).GetMethod(nameof(MeasureAction), BindingFlags.NonPublic | BindingFlags.Static)!
                : typeof(GateAllocations).GetMethod(nameof(MeasureFunc), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(returns);
            Type delegateType = returns == typeof(void) ? typeof(Action) : typeof(Func<>).MakeGenericType(returns);
            Delegate call = workload.CreateDelegate(delegateType, instance);
            return (long)measure.Invoke(null, [call])!;
        }
        finally
        {
            descriptor.GlobalCleanupMethod?.Invoke(instance, null);
        }
    }

    private static long MeasureAction(Action call) => MeasureCore(call, static action => action());

    private static long MeasureFunc<T>(Func<T> call) => MeasureCore(call, static func => Sink<T>.Value = func());

    /// <summary>
    /// Warm-up (at least 30 calls, then until half a second has passed), then the fewest bytes over 10 single calls during which
    /// no garbage collection ran. A collection inside a call can clear weakly held caches (<c>ConditionalWeakTable</c>) halfway
    /// through it, so such a call is not counted. When every attempt saw one, the fewest bytes of all attempts count.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A collection between two calls is not harmless either (issue #839). The runtime holds each type's reflection cache through a
    /// weak handle, so any collection drops it, and the next call that reaches <c>Activator.CreateInstance&lt;T&gt;</c> (the runtime
    /// makes every <c>SafeHandle</c> a P/Invoke returns that way, <c>IncrementalHash.CreateHash</c>'s for one) or an <c>Enum</c> lookup
    /// (<c>Enum.IsDefined</c>, <c>Enum.ToString</c>) builds it again: a few hundred bytes that belong to the collection, not to the
    /// call. The generation-0 budget the gate sets (<c>DOTNET_GCgen0size</c>) does not keep collections away from a call that
    /// allocates large objects, which have a budget of their own: <c>DocumentBuilderBenchmarks.HelloFlow</c> (4.7 MB a call, most of
    /// it large arrays) saw one about every second call, so a call without a collection usually followed one with a collection and
    /// measured 464 bytes more, and whether any of the ten did not was luck.
    /// </para>
    /// <para>
    /// So the measured calls run in a no-GC region (<see cref="GC.TryStartNoGCRegion(long)"/>) sized for them from what a warm-up call
    /// allocated, after one call that is not measured and rebuilds what the collections before it dropped. A case too large for
    /// the region (<see cref="NoCollectionBudget"/>) is measured without one, as before.
    /// </para>
    /// </remarks>
    private static long MeasureCore<TCall>(TCall call, Action<TCall> invoke)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long perCall = 0;
        for (int i = 0; i < WarmUpCalls || clock.Elapsed < WarmUpBudget; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            invoke(call);
            perCall = GC.GetAllocatedBytesForCurrentThread() - before;
            if (i > 100_000)
            {
                break;
            }
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        bool region = TryStartNoCollectionRegion(perCall);
        try
        {
            if (region)
            {
                // Not measured: the first call after a collection pays for what the collection dropped.
                invoke(call);
            }

            long fewest = long.MaxValue;
            long fewestWithCollection = long.MaxValue;
            int clean = 0;
            for (int attempt = 0; attempt < MeasuredCalls * 5 && clean < MeasuredCalls && fewest > 0; attempt++)
            {
                int collections = GC.CollectionCount(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                invoke(call);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (GC.CollectionCount(0) == collections)
                {
                    clean++;
                    fewest = Math.Min(fewest, bytes);
                }
                else
                {
                    fewestWithCollection = Math.Min(fewestWithCollection, bytes);
                }
            }

            return clean > 0 ? fewest : fewestWithCollection;
        }
        finally
        {
            if (region)
            {
                EndNoCollectionRegion();
            }
        }
    }

    /// <summary>
    /// Starts a no-GC region with room for the call that is not measured, the measured calls and one to spare, each allocating
    /// <paramref name="perCall"/> bytes, plus a megabyte for what other threads allocate meanwhile. False (no region) for a call that
    /// allocates nothing, which needs none; for one too large for <see cref="NoCollectionBudget"/>; and when the runtime cannot
    /// reserve the memory.
    /// </summary>
    private static bool TryStartNoCollectionRegion(long perCall)
    {
        if (perCall <= 0 || perCall > (NoCollectionBudget - Slack) / (MeasuredCalls + 2))
        {
            return false;
        }

        try
        {
            return GC.TryStartNoGCRegion((perCall * (MeasuredCalls + 2)) + Slack);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Ends the region, unless the runtime already ended it because the calls allocated more than it had room for.</summary>
    private static void EndNoCollectionRegion()
    {
        if (System.Runtime.GCSettings.LatencyMode != System.Runtime.GCLatencyMode.NoGCRegion)
        {
            return;
        }

        try
        {
            GC.EndNoGCRegion();
        }
        catch (InvalidOperationException)
        {
            // The region ended between the check and the call; there is nothing left to end.
        }
    }

    private static void Set(Type type, object? target, string name, object? value)
    {
        if (type.GetProperty(name, MemberFlags) is { } property)
        {
            property.SetValue(target, value);
        }
        else if (type.GetField(name, MemberFlags) is { } field)
        {
            field.SetValue(target, value);
        }
        else
        {
            throw new InvalidOperationException($"{type.Name} has no parameter member {name}");
        }
    }

    /// <summary>Keeps a benchmark's result alive without boxing it, as BenchmarkDotNet's consumer does.</summary>
    private static class Sink<T>
    {
        public static T? Value;
    }
}
